#
# SPDX-License-Identifier: MIT
# Copyright (c) 1985-2026 Ronny Hansen
# RetroCore Labs - https://github.com/RetroCoreLabs
# RetroIO - Accessing yesterday's data with today's standards
#
# XPING in Python: an XMSG client plugged into RetroServer's node over the program port (gRPC + protobuf),
# with no RetroIO code at all - only the code Python's gRPC tools generate from xmsg_plugin.proto.
#
# It sends "PING n" to the server named XECHO (the echo program, xmsg-echo echo) three times: the first as a
# letter to the NAME, the rest straight to the server's magic number that the first answer came from. Same
# lines as the C# and PLANC XPING: "XPING n SENT", "XPING n GOT text", "XPING DONE".
#
# Generate the two modules first, in the folder this file is run from (see other-languages.md):
#   python -m grpc_tools.protoc -I <folder of xmsg_plugin.proto> --python_out=. --grpc_python_out=. xmsg_plugin.proto
#
# Run:  python xping.py [node address, default 127.0.0.1:5011] [token, default none]
# A real program reads the token from a settings file; it is an argument here only to keep the example short.

import queue
import sys
import threading

import grpc

import xmsg_plugin_pb2 as pb
import xmsg_plugin_pb2_grpc as pb_grpc

XMTRE = 4          # message type: one of our own messages came back undelivered
XFSEC = 0x0200     # send option: secure (return the message if it cannot be delivered)
XROUT_OK = 0       # XROUT status XRSOK
PATIENCE = 10.0    # seconds to wait for each answer


class Node:
    """One Connect stream: requests out, answers matched by id, arrivals queued."""

    def __init__(self, address):
        self._channel = grpc.insecure_channel(address)
        self._outgoing = queue.Queue()
        self._answers = {}
        self._lock = threading.Lock()
        self._next_id = 1
        self.arrivals = queue.Queue()
        stub = pb_grpc.XmsgPluginHostStub(self._channel)
        self._events = stub.Connect(iter(self._outgoing.get, None))
        threading.Thread(target=self._read, daemon=True).start()

    def _read(self):
        # Answers and arrivals come on the same stream, in any order.
        try:
            for event in self._events:
                kind = event.WhichOneof("body")
                if kind == "result":
                    with self._lock:
                        waiter = self._answers.pop(event.result.answers_id, None)
                    if waiter is not None:
                        waiter.put(event.result)
                elif kind == "arrived":
                    self.arrivals.put(event.arrived)
        except grpc.RpcError:
            # The stream ended: we closed it, or RetroServer went away. Either way, nothing more comes.
            pass

    def call(self, **body):
        with self._lock:
            request_id = self._next_id
            self._next_id += 1
            waiter = queue.Queue(1)
            self._answers[request_id] = waiter
        self._outgoing.put(pb.PluginRequest(id=request_id, **body))
        return waiter.get(timeout=PATIENCE)

    def close(self):
        self._outgoing.put(None)
        self._channel.close()


def main():
    address = sys.argv[1] if len(sys.argv) > 1 else "127.0.0.1:5011"
    token = sys.argv[2] if len(sys.argv) > 2 else ""
    node = Node(address)
    try:
        hello = node.call(hello=pb.Hello(plugin_name="xping-python", version="1", token=token,
                                         protocol_revision=pb.PROTOCOL_REVISION_CURRENT))
        if hello.status != 1:
            print("XPING ERROR HELLO %d %s" % (hello.status, hello.text))
            return 1

        opened = node.call(open_port=pb.OpenPort())
        if opened.status < 0:
            print("XPING ERROR OPENPORT %d" % opened.status)
            return 1
        me = opened.value

        server = None
        for n in range(1, 4):
            data = ("PING %d" % n).encode("ascii")
            if server is None:
                # The first message goes to the NAME; XROUT forwards it to whoever holds it.
                sent = node.call(send_letter=pb.SendLetter(name="XECHO", from_magic=me, data=data))
                if sent.status != XROUT_OK:
                    print("XPING ERROR SENDLETTER %d" % sent.status)
                    return 1
            else:
                sent = node.call(send=pb.Send(from_magic=me, to_magic=server, data=data, flags=XFSEC))
                if sent.status < 0:
                    print("XPING ERROR SEND %d" % sent.status)
                    return 1
            print("XPING %d SENT" % n)

            try:
                arrived = node.arrivals.get(timeout=PATIENCE)
            except queue.Empty:
                print("XPING ERROR NO ANSWER TO %d" % n)
                return 1
            if arrived.message_type == XMTRE:
                print("XPING ERROR PING RETURNED UNDELIVERED")
                return 1

            text = arrived.data.decode("ascii")
            print("XPING %d GOT %s" % (n, text))
            if text != "PONG %d" % n:
                print("XPING ERROR WRONG ANSWER TO %d" % n)
                return 1
            server = arrived.from_magic

        node.call(close_port=pb.ClosePort(magic=me))
        print("XPING DONE")
        return 0
    finally:
        node.close()


if __name__ == "__main__":
    sys.exit(main())
