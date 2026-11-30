//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;

using RetroIO.Protocols.Xmsg.Node.Seam;

namespace RetroIO.Protocols.Xmsg.Plugins.Server
{
    /// <summary>
    /// The kind of link a frame went over, as written in the frame log.
    /// </summary>
    public enum XmsgLinkKind
    {
        /// <summary>
        /// A link added without a kind (written as <c>other</c>).
        /// </summary>
        Other = 0,

        /// <summary>
        /// The Ethernet segment (written as <c>ethernet</c>).
        /// </summary>
        Ethernet = 1,

        /// <summary>
        /// An HDLC line over TCP (written as <c>hdlc-tcp</c>).
        /// </summary>
        HdlcTcp = 2,

        /// <summary>
        /// An HDLC line on a serial port (written as <c>hdlc-serial</c>).
        /// </summary>
        HdlcSerial = 3,
    }

    /// <summary>
    /// Writes every raw XMSG frame the node sends and receives to a text file, one line each: the time
    /// (UTC), the link, the direction, the length and the bytes in hex.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A line looks like <c>2026-11-30T18:22:56.1234567Z hdlc-tcp sent 4 0102AB0F</c>. The direction is
    /// <c>sent</c> or <c>received</c>. The bytes are the frame as it is handed to or taken from the
    /// link: on Ethernet the XMSG datagram the link carries, on HDLC the LAPB information field.
    /// </para>
    /// <para>
    /// <see cref="Record"/> is called on the node's own threads, so it only copies the frame into a
    /// pooled buffer and queues it; one background thread turns the queue into text and writes it.
    /// When the queue holds <see cref="MaxQueued"/> frames, further frames are dropped and counted,
    /// and the count is written to the file as soon as there is room again, so a gap is never silent.
    /// </para>
    /// <para>
    /// The file never grows past the size limit: before a line would take it over the limit, the file
    /// is closed and renamed to <c>name.1</c> (the older <c>name.1</c> to <c>name.2</c>, and so on,
    /// the oldest beyond the number kept is deleted), and a new file is started. So at most
    /// (old files kept + 1) times the size limit is used on the disc.
    /// </para>
    /// </remarks>
    public sealed class XmsgFrameLog : IDisposable
    {
        /// <summary>
        /// The most frames waiting to be written; more are dropped and counted.
        /// </summary>
        public const int MaxQueued = 10000;

        /// <summary>
        /// The smallest size limit taken, in bytes; a smaller one is raised to this.
        /// </summary>
        public const long MinMaxBytes = 4096;

        private const string TimeFormat = "yyyy-MM-ddTHH:mm:ss.fffffffZ";

        private readonly string _path;
        private readonly long _maxBytes;
        private readonly int _keepFiles;
        private readonly XmsgLogHandler? _log;
        private readonly ConcurrentQueue<Entry> _queue = new ConcurrentQueue<Entry>();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly Thread _writer;
        private readonly object _flushGate = new object();
        private int _queued;
        private long _dropped;
        private long _droppedNoted;
        private long _written;
        private long _taken;
        private volatile bool _stopping;
        private FileStream? _file;
        private long _size;
        private char[] _chars = new char[256];
        private byte[] _bytes = new byte[256];

        /// <summary>
        /// Opens (or goes on with) the log file and starts the background writer.
        /// </summary>
        /// <param name="path">
        /// The file to write. Its folder is made when it does not exist.
        /// </param>
        /// <param name="maxBytes">
        /// The most bytes in one file before it is rolled over; at least <see cref="MinMaxBytes"/>.
        /// </param>
        /// <param name="keepFiles">
        /// How many rolled-over files to keep beside the one being written; at least 1.
        /// </param>
        /// <param name="log">
        /// Where a failure to write is reported, or null.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="path"/> is null or empty.
        /// </exception>
        public XmsgFrameLog(string path, long maxBytes, int keepFiles, XmsgLogHandler? log)
        {
            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentException("A file path is needed.", nameof(path));
            }

            _path = Path.GetFullPath(path);
            _maxBytes = maxBytes < MinMaxBytes ? MinMaxBytes : maxBytes;
            _keepFiles = keepFiles < 1 ? 1 : keepFiles;
            _log = log;

            string? folder = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            OpenFile();
            _writer = new Thread(WriterLoop) { IsBackground = true, Name = "XMSG frame log" };
            _writer.Start();
        }

        /// <summary>
        /// Gets the full path of the file being written.
        /// </summary>
        public string FilePath
        {
            get { return _path; }
        }

        /// <summary>
        /// Gets the number of frames dropped because the queue was full, since start.
        /// </summary>
        public long Dropped
        {
            get { return Interlocked.Read(ref _dropped); }
        }

        /// <summary>
        /// Gives the name a link kind has in the file.
        /// </summary>
        /// <param name="kind">
        /// The link kind.
        /// </param>
        /// <returns>
        /// <c>ethernet</c>, <c>hdlc-tcp</c>, <c>hdlc-serial</c> or <c>other</c>.
        /// </returns>
        public static string LinkName(XmsgLinkKind kind)
        {
            switch (kind)
            {
                case XmsgLinkKind.Ethernet:
                    return "ethernet";
                case XmsgLinkKind.HdlcTcp:
                    return "hdlc-tcp";
                case XmsgLinkKind.HdlcSerial:
                    return "hdlc-serial";
                default:
                    return "other";
            }
        }

        /// <summary>
        /// Queues one frame for the file. Copies it, so the caller may reuse its buffer at once.
        /// </summary>
        /// <param name="link">
        /// The link it went over.
        /// </param>
        /// <param name="sent">
        /// True for a frame sent to the peer, false for one received from it.
        /// </param>
        /// <param name="frame">
        /// The frame's bytes.
        /// </param>
        public void Record(XmsgLinkKind link, bool sent, ReadOnlySpan<byte> frame)
        {
            if (_stopping)
            {
                return;
            }

            if (Interlocked.Increment(ref _queued) > MaxQueued)
            {
                Interlocked.Decrement(ref _queued);
                Interlocked.Increment(ref _dropped);
                return;
            }

            long ticks = DateTime.UtcNow.Ticks;
            byte[] copy = ArrayPool<byte>.Shared.Rent(frame.Length == 0 ? 1 : frame.Length);
            frame.CopyTo(copy);
            _queue.Enqueue(new Entry(ticks, link, sent, copy, frame.Length));
            Interlocked.Increment(ref _taken);
            _wake.Set();
        }

        /// <summary>
        /// Waits until every frame queued before the call is in the file (written and flushed).
        /// </summary>
        /// <param name="timeout">
        /// How long to wait at most.
        /// </param>
        /// <returns>
        /// True when everything queued is written; false when the time ran out.
        /// </returns>
        public bool Flush(TimeSpan timeout)
        {
            long target = Interlocked.Read(ref _taken);
            DateTime until = DateTime.UtcNow + timeout;
            _wake.Set();
            lock (_flushGate)
            {
                while (Interlocked.Read(ref _written) < target)
                {
                    TimeSpan left = until - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero)
                    {
                        return false;
                    }

                    Monitor.Wait(_flushGate, left);
                }
            }

            return true;
        }

        /// <summary>
        /// Writes what is still queued, stops the writer and closes the file.
        /// </summary>
        public void Dispose()
        {
            if (_stopping)
            {
                return;
            }

            _stopping = true;
            _wake.Set();
            _writer.Join();
            _wake.Dispose();
        }

        /// <summary>
        /// The background writer: waits for frames and writes them, until stopped.
        /// </summary>
        private void WriterLoop()
        {
            while (!_stopping)
            {
                _wake.WaitOne(500);
                WriteQueued();
            }

            // One more turn, so frames queued just before the stop are written too.
            WriteQueued();
            _file?.Dispose();
            _file = null;
        }

        /// <summary>
        /// Writes every queued frame and flushes the file.
        /// </summary>
        private void WriteQueued()
        {
            int count = 0;
            while (_queue.TryDequeue(out Entry entry))
            {
                Interlocked.Decrement(ref _queued);
                WriteDroppedNote();
                try
                {
                    WriteEntry(entry);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(entry.Buffer);
                }

                count++;
            }

            WriteDroppedNote();
            try
            {
                _file?.Flush();
            }
            catch (IOException ex)
            {
                _log?.Invoke("[framelog] could not write " + _path + ": " + ex.Message);
            }

            if (count > 0)
            {
                lock (_flushGate)
                {
                    Interlocked.Add(ref _written, count);
                    Monitor.PulseAll(_flushGate);
                }
            }
        }

        /// <summary>
        /// Writes a note line for the frames dropped since the last note, when there are any.
        /// </summary>
        private void WriteDroppedNote()
        {
            long dropped = Interlocked.Read(ref _dropped);
            if (dropped > _droppedNoted)
            {
                WriteText("# " + (dropped - _droppedNoted) + " frame(s) not logged here: the queue was full\n");
                _droppedNoted = dropped;
            }
        }

        /// <summary>
        /// Turns one frame into a line and writes it.
        /// </summary>
        /// <param name="entry">
        /// The frame.
        /// </param>
        private void WriteEntry(Entry entry)
        {
            // Time, link, direction, length, hex, newline.
            int need = TimeFormat.Length + 1 + 12 + 1 + 9 + 1 + 11 + 1 + (entry.Length * 2) + 1;
            if (_chars.Length < need)
            {
                _chars = new char[need * 2];
            }

            Span<char> line = _chars;
            int at = 0;
            new DateTime(entry.Ticks, DateTimeKind.Utc).TryFormat(line, out int used, TimeFormat, System.Globalization.CultureInfo.InvariantCulture);
            at += used;
            line[at++] = ' ';
            at += Put(line.Slice(at), LinkName(entry.Link));
            line[at++] = ' ';
            at += Put(line.Slice(at), entry.Sent ? "sent" : "received");
            line[at++] = ' ';
            entry.Length.TryFormat(line.Slice(at), out used, default, System.Globalization.CultureInfo.InvariantCulture);
            at += used;
            line[at++] = ' ';
            Convert.TryToHexString(new ReadOnlySpan<byte>(entry.Buffer, 0, entry.Length), line.Slice(at), out used);
            at += used;
            line[at++] = '\n';

            if (at > _maxBytes)
            {
                // One frame bigger than a whole file: write what it was, not its bytes.
                WriteText(new string(line.Slice(0, TimeFormat.Length)) + " " + LinkName(entry.Link) + " "
                    + (entry.Sent ? "sent" : "received") + " " + entry.Length + " (too long for the size limit; bytes not logged)\n");
                return;
            }

            WriteChars(line.Slice(0, at));
        }

        /// <summary>
        /// Copies a word into a line.
        /// </summary>
        /// <param name="target">
        /// Where it goes.
        /// </param>
        /// <param name="text">
        /// The word.
        /// </param>
        /// <returns>
        /// The number of characters written.
        /// </returns>
        private static int Put(Span<char> target, string text)
        {
            text.AsSpan().CopyTo(target);
            return text.Length;
        }

        /// <summary>
        /// Writes a line of text (only for the rare notes, so it may allocate).
        /// </summary>
        /// <param name="text">
        /// The line, with its newline.
        /// </param>
        private void WriteText(string text)
        {
            WriteChars(text.AsSpan());
        }

        /// <summary>
        /// Writes ASCII characters to the file, rolling it over first when they would not fit.
        /// </summary>
        /// <param name="chars">
        /// The characters (all ASCII).
        /// </param>
        private void WriteChars(ReadOnlySpan<char> chars)
        {
            if (_bytes.Length < chars.Length)
            {
                _bytes = new byte[chars.Length * 2];
            }

            int length = Encoding.ASCII.GetBytes(chars, _bytes);
            try
            {
                if (_size + length > _maxBytes)
                {
                    RollOver();
                }

                if (_file == null)
                {
                    return;
                }

                _file.Write(_bytes, 0, length);
                _size += length;
            }
            catch (IOException ex)
            {
                _log?.Invoke("[framelog] could not write " + _path + ": " + ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                _log?.Invoke("[framelog] could not write " + _path + ": " + ex.Message);
            }
        }

        /// <summary>
        /// Closes the file, shifts the old files one number up (dropping the oldest), and starts a new one.
        /// </summary>
        private void RollOver()
        {
            _file?.Dispose();
            _file = null;

            string oldest = _path + "." + _keepFiles;
            if (File.Exists(oldest))
            {
                File.Delete(oldest);
            }

            for (int i = _keepFiles - 1; i >= 1; i--)
            {
                string from = _path + "." + i;
                if (File.Exists(from))
                {
                    File.Move(from, _path + "." + (i + 1));
                }
            }

            if (File.Exists(_path))
            {
                File.Move(_path, _path + ".1");
            }

            OpenFile();
        }

        /// <summary>
        /// Opens the file for adding at its end, and notes its size.
        /// </summary>
        private void OpenFile()
        {
            _file = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read);
            _size = _file.Length;
        }

        /// <summary>
        /// One frame waiting to be written.
        /// </summary>
        private readonly struct Entry
        {
            /// <summary>
            /// Initialises the entry.
            /// </summary>
            /// <param name="ticks">
            /// The time it was recorded, in UTC ticks.
            /// </param>
            /// <param name="link">
            /// The link.
            /// </param>
            /// <param name="sent">
            /// True for sent, false for received.
            /// </param>
            /// <param name="buffer">
            /// A pooled copy of the frame; may be longer than <paramref name="length"/>.
            /// </param>
            /// <param name="length">
            /// The number of bytes in the frame.
            /// </param>
            public Entry(long ticks, XmsgLinkKind link, bool sent, byte[] buffer, int length)
            {
                Ticks = ticks;
                Link = link;
                Sent = sent;
                Buffer = buffer;
                Length = length;
            }

            /// <summary>
            /// Gets the time it was recorded, in UTC ticks.
            /// </summary>
            public long Ticks { get; }

            /// <summary>
            /// Gets the link.
            /// </summary>
            public XmsgLinkKind Link { get; }

            /// <summary>
            /// Gets a value indicating whether the frame was sent (true) or received (false).
            /// </summary>
            public bool Sent { get; }

            /// <summary>
            /// Gets the pooled copy of the frame.
            /// </summary>
            public byte[] Buffer { get; }

            /// <summary>
            /// Gets the number of bytes in the frame.
            /// </summary>
            public int Length { get; }
        }
    }
}
