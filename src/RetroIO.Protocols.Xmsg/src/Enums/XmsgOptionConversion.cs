//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Xmsg
{
    /// <summary>
    /// Converts between the MON 200B send options (<see cref="XmsgOption"/>) and the XMSG sub-header role byte, by
    /// the bytes a real SINTRAN put on the wire.
    /// </summary>
    /// <remarks>
    /// <para><b>The role byte is NOT the high byte of the option word</b></para>
    /// <para>
    /// Measured on real SINTRAN III VSX/500 L in nd100x, 2026-12-06, a program's XFSND to another system over HDLC
    /// (nd-lang commit 036977fc, docs/measurements/xmsg-remote-hdlc-2026-12-06.md section 3, probe MONYQ; one
    /// run). Frame flags then role byte:
    ///  - no option: 82h then 00h.
    ///  - XFSEC: 82h then 84h.
    ///  - XFHIP: 82h then 10h.
    ///  - XFSEC and XFHIP: 82h then 94h.
    ///  - XROUT forwarding a program's letter, which it sends with XFFWD and XFSEC: 86h then E4h.
    /// The old rule (the high byte of the option word) gave 02h for XFSEC and 20h for XFHIP. A D100 capture agrees
    /// with the measurement: CHATSV sends with XFSEC and its Welcome came off the wire with 84h.
    /// </para>
    /// <para>
    /// The second slice (nd-lang docs/measurements/xmsg-remote-hdlc-2-2026-12-06.md section 6, probes MONYR and
    /// MONYS, two boots) measured more of a program's own XFSND frames, all with frame flags 82h:
    ///  - XFTCM, XFWTF, XFWAK, each alone: role 00h (they give no role bit).
    ///  - XFBNC alone: role 08h.
    ///  - XFROU and XFRRO together (a letter straight to the other system's XROUT): role 00h.
    /// These are send-only: what a SINTRAN does with an incoming 08h is not measured, and 00h already reads as no
    /// options. XFROU, XFRRO and XFSEC together gave 80h from a probe and C4h from XMSG-COMMAND, so it is NOT
    /// known and stays out.
    /// </para>
    /// <para>
    /// Only these are known. Any other set of options has no measured byte, so <see cref="TryToRoleByte"/>
    /// says so instead of making one up, and <see cref="TryFromRoleByte"/> does not claim to know what an unmeasured
    /// byte means. Bits below bit 8 of the option word (the function code, XFSYS) never reach the role byte.
    /// </para>
    /// </remarks>
    public static class XmsgOptionConversion
    {
        /// <summary>
        /// The option bits that can reach the role byte: the high byte of the option word.
        /// </summary>
        private const ushort WireOptionBits = 0xFF00;

        /// <summary>
        /// Gives the role byte SINTRAN sends for a set of send options, when it has been measured.
        /// </summary>
        /// <param name="options">
        /// The option word; bits below bit 8 are ignored.
        /// </param>
        /// <param name="role">
        /// The role byte, or 0 when not known.
        /// </param>
        /// <returns>
        /// True when the options are one of the measured sets.
        /// </returns>
        public static bool TryToRoleByte(XmsgOption options, out byte role)
        {
            switch ((ushort)((ushort)options & WireOptionBits))
            {
                case 0:
                    role = 0x00;
                    return true;
                case (ushort)XmsgOption.XFSEC:
                    role = 0x84;
                    return true;
                case (ushort)XmsgOption.XFHIP:
                    role = 0x10;
                    return true;
                case (ushort)(XmsgOption.XFSEC | XmsgOption.XFHIP):
                    role = 0x94;
                    return true;
                case (ushort)(XmsgOption.XFFWD | XmsgOption.XFSEC):
                    role = 0xE4;
                    return true;
                case (ushort)XmsgOption.XFTCM:
                case (ushort)XmsgOption.XFWTF:
                case (ushort)XmsgOption.XFWAK:
                case (ushort)(XmsgOption.XFROU | XmsgOption.XFRRO):
                    role = 0x00;
                    return true;
                case (ushort)XmsgOption.XFBNC:
                    role = 0x08;
                    return true;
                default:
                    role = 0;
                    return false;
            }
        }

        /// <summary>
        /// Gives the send options a measured role byte stands for.
        /// </summary>
        /// <param name="role">
        /// The role byte read from XMSG sub-header offset 17.
        /// </param>
        /// <param name="options">
        /// The options, or none when the byte is not one of the measured ones.
        /// </param>
        /// <returns>
        /// True when the byte is one of the measured ones.
        /// </returns>
        public static bool TryFromRoleByte(byte role, out XmsgOption options)
        {
            switch (role)
            {
                case 0x00:
                    options = 0;
                    return true;
                case 0x84:
                    options = XmsgOption.XFSEC;
                    return true;
                case 0x10:
                    options = XmsgOption.XFHIP;
                    return true;
                case 0x94:
                    options = XmsgOption.XFSEC | XmsgOption.XFHIP;
                    return true;
                case 0xE4:
                    options = XmsgOption.XFFWD | XmsgOption.XFSEC;
                    return true;
                default:
                    options = 0;
                    return false;
            }
        }
    }
}
