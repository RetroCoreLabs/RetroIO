//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using RetroIO.Protocols.Xmsg.Live;
using RetroIO.Protocols.Xmsg.Live.Seam;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// What the live D100 tests change at the close of the file source, for the XMSG error 27
    /// measurement (BUGS.md): which of our two close events starts D100's link kill.
    /// </summary>
    public enum LiveD100CloseVariant
    {
        /// <summary>
        /// The product's close, unchanged: the DISC, then the TCP close.
        /// </summary>
        AsNow,

        /// <summary>
        /// The DISC goes out as now, but the TCP line stays open for
        /// <see cref="LiveD100Close.KeepLineFor"/> after the close.
        /// </summary>
        KeepLine,

        /// <summary>
        /// No DISC reaches D100 (the line drops it); the TCP close comes as now.
        /// </summary>
        NoDisc,
    }

    /// <summary>
    /// Reads and applies <see cref="LiveD100CloseVariant"/> for the live D100 tests. Test harness
    /// only: the product's close is not changed.
    /// </summary>
    public static class LiveD100Close
    {
        /// <summary>
        /// The environment variable that names the variant: empty or absent for the close as now,
        /// <c>keep-line</c> or <c>no-disc</c>.
        /// </summary>
        public const string Variable = "RETROIO_D100_CLOSE_VARIANT";

        /// <summary>
        /// How long <see cref="LiveD100CloseVariant.KeepLine"/> keeps the TCP line open.
        /// </summary>
        public static readonly TimeSpan KeepLineFor = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Reads the variant from a value of <see cref="Variable"/>.
        /// </summary>
        /// <param name="value">
        /// The value, or null.
        /// </param>
        /// <returns>
        /// The variant named.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown for a value that names no variant, so a typing error cannot run the measurement
        /// as the ordinary close.
        /// </exception>
        public static LiveD100CloseVariant Parse(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return LiveD100CloseVariant.AsNow;
            }

            if (value == "keep-line")
            {
                return LiveD100CloseVariant.KeepLine;
            }

            if (value == "no-disc")
            {
                return LiveD100CloseVariant.NoDisc;
            }

            throw new ArgumentException(Variable + " = '" + value + "' names no close variant (keep-line, no-disc, or empty).", nameof(value));
        }

        /// <summary>
        /// Reads the variant from <see cref="Variable"/>.
        /// </summary>
        /// <returns>
        /// The variant named.
        /// </returns>
        public static LiveD100CloseVariant FromEnvironment()
        {
            return Parse(Environment.GetEnvironmentVariable(Variable));
        }

        /// <summary>
        /// Changes an open file source just before it is closed, as the variant says.
        /// </summary>
        /// <param name="variant">
        /// The variant.
        /// </param>
        /// <param name="source">
        /// The open file source.
        /// </param>
        /// <param name="note">
        /// Where a log line about the change goes.
        /// </param>
        /// <returns>
        /// For <see cref="LiveD100CloseVariant.KeepLine"/>, the TCP line, taken away from the link
        /// so its close does not close it; the caller closes it after <see cref="KeepLineFor"/>.
        /// Otherwise null.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the link or its line is not found under the source, so a variant asked for
        /// is never silently not applied.
        /// </exception>
        public static IDisposable? Prepare(LiveD100CloseVariant variant, object? source, Action<string> note)
        {
            if (variant == LiveD100CloseVariant.AsNow)
            {
                return null;
            }

            const BindingFlags Field = BindingFlags.Instance | BindingFlags.NonPublic;
            if (variant == LiveD100CloseVariant.NoDisc)
            {
                object? adapter = CosmosFileSourceLiveTests.FindObject(source, o => o is LapbLayerAdapter);
                FieldInfo? transport = typeof(LapbLayerAdapter).GetField("_transport", Field);
                if (adapter == null || transport == null)
                {
                    throw new InvalidOperationException("close variant no-disc: the LAPB adapter or its _transport field was not found.");
                }

                transport.SetValue(adapter, new NoDiscLine((IByteDuplex)transport.GetValue(adapter)!, note));
                note("[test] close variant NoDisc: a DISC will not reach D100; the TCP close comes as now");
                return null;
            }

            object? link = CosmosFileSourceLiveTests.FindObject(source, o => o.GetType().Name == "CosmosLink");
            FieldInfo? lineField = link?.GetType().GetField("_line", Field);
            if (link == null || lineField == null || lineField.GetValue(link) is not IDisposable line)
            {
                throw new InvalidOperationException("close variant keep-line: the COSMOS link or its TCP line was not found.");
            }

            // The adapter keeps its own reference for the DISC; only the link's close of the line is
            // taken away.
            lineField.SetValue(link, null);
            return line;
        }
    }

    /// <summary>
    /// A line that passes every frame on except a LAPB DISC, which it drops and notes.
    /// </summary>
    /// <remarks>
    /// The adapter writes one whole HDLC frame per write (opening flag, byte-stuffed address,
    /// control, ..., closing flag), so the control octet is the second octet after the flag once
    /// the escapes are undone. A DISC's control is 0x43, or 0x53 with the P bit.
    /// </remarks>
    public sealed class NoDiscLine : IByteDuplex
    {
        private readonly IByteDuplex _inner;
        private readonly Action<string>? _note;

        /// <summary>
        /// Initializes a new instance of the <see cref="NoDiscLine"/> class.
        /// </summary>
        /// <param name="inner">
        /// The real line.
        /// </param>
        /// <param name="note">
        /// Where each dropped DISC is noted, or null.
        /// </param>
        public NoDiscLine(IByteDuplex inner, Action<string>? note)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _note = note;
        }

        /// <inheritdoc/>
        public Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return _inner.ReadAsync(buffer, offset, count, cancellationToken);
        }

        /// <inheritdoc/>
        public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            int control = ControlOf(data.Span);
            if ((control & 0xEF) == 0x43)
            {
                _note?.Invoke("[test] close variant NoDisc: DISC dropped, wire " + Convert.ToHexString(data.Span));
                return Task.CompletedTask;
            }

            return _inner.WriteAsync(data, cancellationToken);
        }

        private static int ControlOf(ReadOnlySpan<byte> wire)
        {
            int at = 0;
            if (at < wire.Length && wire[at] == 0x7E)
            {
                at++;
            }

            // Octet 0 is the address, octet 1 the control.
            for (int octet = 0; octet < 2 && at < wire.Length; octet++)
            {
                int value = wire[at++];
                if (value == 0x7D && at < wire.Length)
                {
                    value = wire[at++] ^ 0x20;
                }

                if (octet == 1)
                {
                    return value;
                }
            }

            return -1;
        }
    }
}
