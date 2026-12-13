//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

using RetroIO.Protocols.Xmsg.Live;
using RetroIO.Protocols.Xmsg.Live.Seam;

namespace RetroIO.Protocols.Xmsg.Hosting
{
    /// <summary>
    /// The steps a node must take on the way down, while it can still transmit: log the TAD users
    /// out, then (on HDLC) say goodbye at the link layer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Call both from the place where the link is still up and nothing else is sending: the HDLC
    /// adapter's <c>Stopping</c> event (it fires on the pump thread before the closing flush), or
    /// the end of an Ethernet pump loop before the link is disposed.
    /// </para>
    /// <para>
    /// Moved here from the runner (2026-11-09). The runner did both on HDLC and NEITHER on
    /// Ethernet, so an Ethernet run that was stopped left the peer holding open sessions.
    /// </para>
    /// </remarks>
    public static class XmsgNodeShutdown
    {
        /// <summary>
        /// Logs every open TAD session out and sends the frames now.
        /// </summary>
        /// <param name="node">
        /// The node whose TAD server holds the sessions.
        /// </param>
        /// <param name="log">
        /// Where the number of frames sent is reported. Null discards it.
        /// </param>
        /// <returns>
        /// The number of frames sent; 0 when no session was open.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="node"/> is null.
        /// </exception>
        /// <remarks>
        /// LOG THE USERS OUT WHILE WE CAN STILL TRANSMIT. Stopping the runner with sessions open
        /// killed D100's XMSG on 2026-08-17 - it was left holding half a session each and took a
        /// fatal internal inconsistency, costing an emulator restart. A forced kill runs none of
        /// this, so the operating rule stands as well: get the users out before stopping a server
        /// the ND is still talking to.
        /// </remarks>
        public static int LogOutTadSessions(XmsgHostedNode node, XmsgLogHandler? log)
        {
            if (node == null)
            {
                throw new ArgumentNullException(nameof(node));
            }

            IReadOnlyList<XmsgFrame> teardown = node.TadServer.ShutdownAllSessions(node.Host.ServerHost);
            if (teardown.Count == 0)
            {
                return 0;
            }

            log?.Invoke($"[tad] stopping: logging out the open session(s), {teardown.Count} frame(s).");
            return node.Host.SendFrames(teardown);
        }

        /// <summary>
        /// Sends a LAPB DISC unless the link is already down or going down.
        /// </summary>
        /// <param name="link">
        /// The LAPB link under the HDLC adapter.
        /// </param>
        /// <param name="log">
        /// Where the DISC is reported. Null discards it.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when a DISC was queued.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="link"/> is null.
        /// </exception>
        /// <remarks>
        /// AND SAY GOODBYE AT THE LINK LAYER TOO. Without this the next connection sat repeating
        /// SABM for ever and had to be rescued by hand from the machine with
        /// <c>X-C: STOP-LINK</c> and <c>START-LINK</c>. It happened on ordinary exits as well as
        /// hard kills, because <c>LapbLayer.Disconnect</c> existed and nothing called it: we closed
        /// the socket and left D100 holding a link it still believed was up.
        /// </remarks>
        public static bool DisconnectLapb(LapbLayer link, XmsgLogHandler? log)
        {
            if (link == null)
            {
                throw new ArgumentNullException(nameof(link));
            }

            if (link.State == LapbLayerState.Disconnected
                || link.State == LapbLayerState.DiscSent)
            {
                return false;
            }

            log?.Invoke("[link] stopping: sending DISC so the peer does not hold the link.");
            link.Disconnect(Environment.TickCount64);
            return true;
        }

        /// <summary>
        /// The longest wait at a close for the peer to acknowledge our I frames before the DISC goes anyway.
        /// </summary>
        public static readonly TimeSpan CloseAcknowledgementLimit = TimeSpan.FromSeconds(5);

        /// <summary>
        /// The wait after the DISC for the peer's UA.
        /// </summary>
        /// <remarks>
        /// A SINTRAN XMSG link drops a DISC in RUN and never answers it (NDInsight
        /// SINTRAN/XMSG/DOC/HDLC-LINK-BRINGUP-STATES-2026-11-10.md, read from the code), so against an
        /// ND this wait is expected to run out; the log says so.
        /// </remarks>
        public static readonly TimeSpan CloseUaLimit = TimeSpan.FromSeconds(2);

        /// <summary>
        /// On an HDLC link that is up and whose pump still runs: waits until the peer has
        /// acknowledged every I frame we sent (at most <paramref name="acknowledgementLimit"/>),
        /// then has the DISC sent and waits <paramref name="uaLimit"/> for its UA, saying in the log
        /// how each wait ended.
        /// </summary>
        /// <param name="adapter">
        /// The adapter whose pump is still running; it alone touches the LAPB layer.
        /// </param>
        /// <param name="link">
        /// The LAPB layer under the adapter, read for the log lines.
        /// </param>
        /// <param name="acknowledgementLimit">
        /// The longest wait for the acknowledgements.
        /// </param>
        /// <param name="uaLimit">
        /// The wait for the UA after the DISC.
        /// </param>
        /// <param name="log">
        /// Where the plain log lines go. Null discards them.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when the peer answered the DISC with UA.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="adapter"/> or <paramref name="link"/> is null.
        /// </exception>
        /// <remarks>
        /// <para>
        /// Measured 2026-12-13 on a D100 copy (RetroIO BUGS, XMSG error 27): the close sent the DISC
        /// 2 ms after our last two I frames, before D100 had acknowledged them, and D100's XMSG died
        /// at the next link kill with one receive buffer still counted. Whether that early DISC is
        /// the cause is not proven; a close that leaves no frame half way is right either way.
        /// </para>
        /// <para>
        /// Moved here from CosmosLink (2026-12-13) so the XMSG node's lines close the same way.
        /// When the pump has not sent the DISC by the end of both waits, nothing is sent here: the
        /// caller's <see cref="DisconnectLapb"/> on the way out sends it then.
        /// </para>
        /// </remarks>
        public static async Task<bool> CloseLapbInOrderAsync(LapbLayerAdapter adapter, LapbLayer link, TimeSpan acknowledgementLimit, TimeSpan uaLimit, XmsgLogHandler? log)
        {
            if (adapter == null)
            {
                throw new ArgumentNullException(nameof(adapter));
            }

            if (link == null)
            {
                throw new ArgumentNullException(nameof(link));
            }

            if (link.State != LapbLayerState.Connected)
            {
                return false;
            }

            string ackSeconds = acknowledgementLimit.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture);
            log?.Invoke("[link] stopping: waiting up to " + ackSeconds + " s for the peer to acknowledge our I frames ("
                + link.Outstanding.ToString(CultureInfo.InvariantCulture) + " outstanding now), then sending DISC.");
            Task<bool> closed = adapter.CloseInOrderAsync(acknowledgementLimit);
            bool answered;
            try
            {
                answered = await closed.WaitAsync(acknowledgementLimit + uaLimit).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                answered = false;
            }

            if (link.DisconnectPending)
            {
                log?.Invoke("[link] stopping: the pump did not send the DISC within the wait; it is sent now without waiting.");
                return false;
            }

            if (link.DisconnectWaitRanOut)
            {
                log?.Invoke("[link] stopping: " + link.OutstandingAtDisconnect.ToString(CultureInfo.InvariantCulture)
                    + " I frame(s) still NOT acknowledged after " + ackSeconds + " s; DISC sent anyway.");
            }
            else
            {
                log?.Invoke("[link] stopping: every I frame acknowledged; DISC sent.");
            }

            log?.Invoke(answered
                ? "[link] stopping: the peer answered the DISC with UA."
                : "[link] stopping: no UA to our DISC within " + uaLimit.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)
                    + " s; closing the line anyway.");
            return answered;
        }

        /// <summary>
        /// Runs an HDLC line's adapter until <paramref name="stoppingToken"/> is cancelled or the
        /// line ends; on a stop, a link that is up is first closed in order
        /// (<see cref="CloseLapbInOrderAsync"/>), and only then is the pump stopped.
        /// </summary>
        /// <param name="adapter">
        /// The line's adapter, not yet running.
        /// </param>
        /// <param name="link">
        /// The LAPB layer under it.
        /// </param>
        /// <param name="stoppingToken">
        /// Cancelled when the line must stop.
        /// </param>
        /// <param name="tick">
        /// The pump's timer resolution, passed to <see cref="LapbLayerAdapter.RunAsync"/>.
        /// </param>
        /// <param name="log">
        /// Where the close's log lines go. Null discards them.
        /// </param>
        /// <returns>
        /// A task that ends as the pump ends: an <see cref="OperationCanceledException"/> or an
        /// <see cref="System.IO.IOException"/> from it is passed on unchanged.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="adapter"/> or <paramref name="link"/> is null.
        /// </exception>
        /// <remarks>
        /// The XMSG node's lines stopped their pump straight from the node's token, so the DISC
        /// went out at once with our last I frames not yet acknowledged - the close CosmosLink
        /// stopped doing on 2026-12-13 (RetroIO e9d02ba7). The adapter's <c>Stopping</c> handler
        /// still runs after this; its <see cref="DisconnectLapb"/> sends nothing when the DISC has
        /// gone already.
        /// </remarks>
        public static async Task RunHdlcLineAsync(LapbLayerAdapter adapter, LapbLayer link, CancellationToken stoppingToken, TimeSpan tick, XmsgLogHandler? log)
        {
            if (adapter == null)
            {
                throw new ArgumentNullException(nameof(adapter));
            }

            if (link == null)
            {
                throw new ArgumentNullException(nameof(link));
            }

            using CancellationTokenSource pump = new CancellationTokenSource();
            using CancellationTokenSource waitForStop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            Task run = adapter.RunAsync(pump.Token, tick);
            Task stopped = Task.Delay(Timeout.Infinite, waitForStop.Token);
            try
            {
                Task first = await Task.WhenAny(run, stopped).ConfigureAwait(false);
                if (first != run)
                {
                    await CloseLapbInOrderAsync(adapter, link, CloseAcknowledgementLimit, CloseUaLimit, log).ConfigureAwait(false);
                }
            }
            finally
            {
                // Ends the wait for a stop when the line ended first, and the pump in every case.
                waitForStop.Cancel();
                pump.Cancel();
            }

            await run.ConfigureAwait(false);
        }

        /// <summary>
        /// Waits until the Ethernet link has sent every parked datagram, or the grace runs out.
        /// </summary>
        /// <param name="link">
        /// The Ethernet link about to be disposed.
        /// </param>
        /// <param name="grace">
        /// The longest wait. The HDLC adapter uses 2 seconds for its own final flush.
        /// </param>
        /// <param name="log">
        /// Where a wait that ran out is reported. Null discards it.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when nothing was left parked; <see langword="false"/> when the
        /// grace ran out first.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="link"/> is null.
        /// </exception>
        /// <remarks>
        /// <para>
        /// Call it after <see cref="LogOutTadSessions"/>. The logout frames are sent at once only
        /// when the peer's send window has room; otherwise the link parks them, and the peer's
        /// acknowledgements (handled on the backend's receive thread) release them. Disposing the
        /// link before that loses them, which is the exact case the logout exists to prevent.
        /// </para>
        /// <para>
        /// The wait is bounded so a peer that has gone away cannot hang the exit.
        /// </para>
        /// </remarks>
        public static async Task<bool> WaitForEthernetQueueAsync(EthernetLink link, TimeSpan grace, XmsgLogHandler? log)
        {
            if (link == null)
            {
                throw new ArgumentNullException(nameof(link));
            }

            Stopwatch waited = Stopwatch.StartNew();
            while (link.QueuedDatagrams > 0)
            {
                if (waited.Elapsed >= grace)
                {
                    log?.Invoke(
                        $"[link] stopping: {link.QueuedDatagrams} datagram(s) still parked after "
                        + $"{grace.TotalSeconds:F1}s; the peer did not open its window. They are dropped.");
                    return false;
                }

                await Task.Delay(20).ConfigureAwait(false);
            }

            return true;
        }
    }
}
