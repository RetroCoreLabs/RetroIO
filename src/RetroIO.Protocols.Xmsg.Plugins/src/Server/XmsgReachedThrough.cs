//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;

namespace RetroIO.Protocols.Xmsg.Plugins.Server
{
    /// <summary>
    /// The node's machines that are reached through a neighbour, read from the setting <c>ReachedThrough</c>: pairs
    /// <c>machine:neighbour</c> separated by commas, such as <c>102:100, 103:100</c>.
    /// </summary>
    /// <remarks>
    /// Each pair says datagrams for the machine go to the neighbour, unchanged, and the neighbour relays them: SINTRAN's
    /// own route kind "via" (XROUT connection type 2), with the hops counted as 2. The neighbour does not have to be the
    /// configured peer; it may be any machine that comes up on a link. A machine reached through itself, through us,
    /// named twice, or system number 0 is refused.
    /// </remarks>
    public static class XmsgReachedThrough
    {
        /// <summary>
        /// Reads the setting.
        /// </summary>
        /// <param name="text">
        /// The setting; null or blank means none.
        /// </param>
        /// <param name="self">
        /// Our own system number, which may not appear in a pair.
        /// </param>
        /// <param name="pairs">
        /// The pairs, machine then neighbour, in the order given; empty when the text is refused.
        /// </param>
        /// <param name="error">
        /// What is wrong, in plain words, when the text is refused; else null.
        /// </param>
        /// <returns>
        /// True when the text is good.
        /// </returns>
        public static bool TryParse(string? text, ushort self, out List<KeyValuePair<ushort, ushort>> pairs, out string? error)
        {
            pairs = new List<KeyValuePair<ushort, ushort>>();
            error = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                return true;
            }

            string[] items = text.Split(',');
            for (int i = 0; i < items.Length; i++)
            {
                string item = items[i].Trim();
                if (item.Length == 0)
                {
                    continue;
                }

                int colon = item.IndexOf(':');
                if (colon < 0
                    || !ushort.TryParse(item.AsSpan(0, colon).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out ushort machine)
                    || !ushort.TryParse(item.AsSpan(colon + 1).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out ushort neighbour))
                {
                    return Refuse(pairs, out error, $"'{item}' is not machine:neighbour, two system numbers 1 to 65535.");
                }

                if (machine == 0 || neighbour == 0)
                {
                    return Refuse(pairs, out error, $"'{item}': system number 0 is no machine.");
                }

                if (machine == neighbour)
                {
                    return Refuse(pairs, out error, $"'{item}': a machine cannot be reached through itself.");
                }

                if (machine == self || neighbour == self)
                {
                    return Refuse(pairs, out error, $"'{item}': {self} is this node.");
                }

                for (int j = 0; j < pairs.Count; j++)
                {
                    if (pairs[j].Key == machine)
                    {
                        return Refuse(pairs, out error, $"Machine {machine} is named twice.");
                    }
                }

                pairs.Add(new KeyValuePair<ushort, ushort>(machine, neighbour));
            }

            return true;
        }

        /// <summary>
        /// Empties the pairs and sets the reason.
        /// </summary>
        /// <param name="pairs">
        /// The pairs read so far.
        /// </param>
        /// <param name="error">
        /// Set to <paramref name="reason"/>.
        /// </param>
        /// <param name="reason">
        /// What is wrong.
        /// </param>
        /// <returns>
        /// Always false.
        /// </returns>
        private static bool Refuse(List<KeyValuePair<ushort, ushort>> pairs, out string? error, string reason)
        {
            pairs.Clear();
            error = reason;
            return false;
        }
    }
}
