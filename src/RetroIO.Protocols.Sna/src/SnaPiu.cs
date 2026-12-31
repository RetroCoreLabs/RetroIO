//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Text;

namespace RetroIO.Protocols.Sna
{
    /// <summary>
    /// A path information unit: transmission header, request/response header and request/response
    /// unit, as it crosses an SDLC link in an I frame (GA27-3136-5 chapters 2 to 4).
    /// </summary>
    /// <remarks>
    /// <para>The RH is present only on the first segment of a BIU (TH mapping field "first" or "only");
    /// a middle or last segment carries RU bytes straight after the TH. A FID F transmission header
    /// carries no RH.</para>
    /// <para>A positive response RU starts with the request code (or NS header) of its request. A
    /// negative response RU starts with four bytes of sense data, then up to three bytes of the
    /// request it answers (page 4-169).</para>
    /// </remarks>
    public readonly ref struct SnaPiu
    {
        private SnaPiu(SnaTransmissionHeader header, bool hasRh, SnaRequestHeader rh, ReadOnlySpan<byte> ru)
        {
            TransmissionHeader = header;
            HasRequestHeader = hasRh;
            RequestHeader = rh;
            Ru = ru;
        }

        /// <summary>
        /// Gets the transmission header.
        /// </summary>
        public SnaTransmissionHeader TransmissionHeader { get; }

        /// <summary>
        /// Gets a value indicating whether a request/response header is present.
        /// </summary>
        public bool HasRequestHeader { get; }

        /// <summary>
        /// Gets the request/response header (default when absent).
        /// </summary>
        public SnaRequestHeader RequestHeader { get; }

        /// <summary>
        /// Gets the request/response unit (or the segment's RU bytes).
        /// </summary>
        public ReadOnlySpan<byte> Ru { get; }

        /// <summary>
        /// Splits a PIU into its parts.
        /// </summary>
        /// <param name="bytes">
        /// The PIU, as carried in the I frame's information field.
        /// </param>
        /// <param name="piu">
        /// The parts.
        /// </param>
        /// <returns>
        /// False when the TH is not known or incomplete, or a first segment has no complete RH.
        /// </returns>
        public static bool TryDecode(ReadOnlySpan<byte> bytes, out SnaPiu piu)
        {
            piu = default;
            if (!SnaTransmissionHeader.TryDecode(bytes, out SnaTransmissionHeader th)) return false;
            ReadOnlySpan<byte> rest = bytes.Slice(th.Length);
            bool firstSegment = th.Fid != SnaFid.FidF && (th.Mapping == SnaMapping.First || th.Mapping == SnaMapping.Only);
            if (!firstSegment)
            {
                piu = new SnaPiu(th, false, default, rest);
                return true;
            }

            if (!SnaRequestHeader.TryDecode(rest, out SnaRequestHeader rh)) return false;
            piu = new SnaPiu(th, true, rh, rest.Slice(3));
            return true;
        }

        /// <summary>
        /// Names the RU: the request or response it is, when the header and table allow.
        /// </summary>
        /// <param name="info">
        /// The request entry.
        /// </param>
        /// <returns>
        /// False when there is no RH, the RU is empty, the category is FMD LU-LU data without a
        /// known NS header, or the code is not in the table.
        /// </returns>
        public bool TryName(out SnaRequestInfo info)
        {
            info = default;
            if (!HasRequestHeader) return false;
            ReadOnlySpan<byte> code = Ru;
            if (RequestHeader.IsResponse && RequestHeader.SenseDataIncluded)
            {
                if (code.Length < 4) return false;
                code = code.Slice(4);
            }

            // FMD with FI = 0 is character-coded or LU-LU data, not a field-formatted NS RU.
            if (RequestHeader.Category == SnaRuCategory.FunctionManagementData && !RequestHeader.FormatIndicator) return false;
            return SnaRequestCodes.TryLookup(RequestHeader.Category, code, out info);
        }

        /// <summary>
        /// The PIU in plain words: TH, RH, and the RU by name, with BIND, sense data and the rest decoded.
        /// </summary>
        /// <returns>
        /// The text, one part per line.
        /// </returns>
        public string Describe()
        {
            StringBuilder text = new StringBuilder(256);
            text.Append("TH: ").Append(TransmissionHeader.ToString());
            if (!HasRequestHeader)
            {
                text.Append("\nRU segment: ").Append(Ru.Length).Append(" bytes");
                return text.ToString();
            }

            text.Append("\nRH: ").Append(RequestHeader.ToString());
            text.Append("\nRU: ");
            bool named = TryName(out SnaRequestInfo info);
            if (RequestHeader.IsResponse)
            {
                text.Append(RequestHeader.Negative ? "-RSP(" : "+RSP(").Append(named ? info.Name : "?").Append(')');
                if (named) text.Append(" to ").Append(info.FullName);
            }
            else if (named)
            {
                text.Append(info.ToString());
            }
            else
            {
                text.Append(RequestHeader.Category == SnaRuCategory.FunctionManagementData ? "FMD data" : "unknown request");
            }

            text.Append(", ").Append(Ru.Length).Append(" bytes");
            if (RequestHeader.IsResponse && RequestHeader.SenseDataIncluded && SnaSense.TryDecode(Ru, out SnaSense sense))
            {
                text.Append("\nsense: ").Append(sense.ToString());
            }

            if (!RequestHeader.IsResponse && named && info.Category == SnaRuCategory.SessionControl && info.Code == SnaBind.RequestCode
                && SnaBind.TryDecode(Ru, out SnaBind bind))
            {
                text.Append('\n').Append(bind.Describe());
            }

            return text.ToString();
        }
    }
}
