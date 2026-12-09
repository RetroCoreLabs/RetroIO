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
    /// The node's table of far machine names, read from the setting <c>RemoteNames</c>: pairs <c>name:machine</c>
    /// separated by commas, such as <c>D102:102, ARCHIVE:102</c>. Several names may point at one machine.
    /// </summary>
    /// <remarks>
    /// <para>
    /// WHY A TABLE. Real SINTRAN's connect letter (XSLET, service 0x41) carries the far machine's NAME as parameter 2,
    /// <c>FE len ASCII-name</c>: NDInsight capture ARCHIVE-2026-07/conn-to-d102-from-100.pcapng frame 508 holds
    /// <c>ff 07 "*TADADM" 00 | fe 04 "D102"</c>. That name comes from XROUT's name table, which DEF-REMOTE fills:
    /// name to machine number, several names per machine allowed (Communication Guide ND-60.134.2, the XSLET text
    /// around lines 2128-2136 and the XSDRN text around lines 2216-2225 of the NDInsight Reference-Manuals copy).
    /// The lab machines happen to be named D and their number because they were defined that way by hand
    /// (NDInsight captures ND-TO-ND-2026-08-08/RIG.md lines 40-49), so "D" + number is only a fallback here.
    /// </para>
    /// <para>
    /// OUR OWN RULES, NOT MEASURED: a name is looked up without regard to case and the letter carries the
    /// spelling written in the table; a name may not hold spaces and may not be all digits (the console reads
    /// all digits as a machine number); a name given twice, an empty name and machine 0 are refused.
    /// </para>
    /// </remarks>
    public sealed class XmsgRemoteNames
    {
        private readonly List<KeyValuePair<string, ushort>> _pairs;

        private XmsgRemoteNames(List<KeyValuePair<string, ushort>> pairs)
        {
            _pairs = pairs;
        }

        /// <summary>
        /// Gets an empty table: every machine gets the fallback name.
        /// </summary>
        public static XmsgRemoteNames Empty { get; } = new XmsgRemoteNames(new List<KeyValuePair<string, ushort>>());

        /// <summary>
        /// Gets the pairs, name then machine, in the order given.
        /// </summary>
        public IReadOnlyList<KeyValuePair<string, ushort>> Pairs => _pairs;

        /// <summary>
        /// Reads the setting.
        /// </summary>
        /// <param name="text">
        /// The setting; null or blank means none.
        /// </param>
        /// <param name="table">
        /// The table; empty when the text is refused.
        /// </param>
        /// <param name="error">
        /// What is wrong, in plain words, when the text is refused; else null.
        /// </param>
        /// <returns>
        /// True when the text is good.
        /// </returns>
        public static bool TryParse(string? text, out XmsgRemoteNames table, out string? error)
        {
            table = Empty;
            error = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                return true;
            }

            List<KeyValuePair<string, ushort>> pairs = new List<KeyValuePair<string, ushort>>();
            string[] items = text.Split(',');
            for (int i = 0; i < items.Length; i++)
            {
                string item = items[i].Trim();
                if (item.Length == 0)
                {
                    continue;
                }

                int colon = item.LastIndexOf(':');
                if (colon < 0
                    || !ushort.TryParse(item.AsSpan(colon + 1).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out ushort machine))
                {
                    error = $"'{item}' is not name:machine, a name and a system number 1 to 65535.";
                    return false;
                }

                string name = item.Substring(0, colon).Trim();
                if (name.Length == 0)
                {
                    error = $"'{item}': the name is empty.";
                    return false;
                }

                if (machine == 0)
                {
                    error = $"'{item}': system number 0 is no machine.";
                    return false;
                }

                if (name.IndexOf(' ') >= 0 || name.IndexOf('\t') >= 0 || name.IndexOf(':') >= 0)
                {
                    error = $"'{item}': a name cannot hold spaces or colons.";
                    return false;
                }

                if (IsAllDigits(name))
                {
                    error = $"'{item}': a name cannot be all digits; that is read as a machine number.";
                    return false;
                }

                for (int j = 0; j < pairs.Count; j++)
                {
                    if (string.Equals(pairs[j].Key, name, StringComparison.OrdinalIgnoreCase))
                    {
                        error = $"The name {name} is given twice.";
                        return false;
                    }
                }

                pairs.Add(new KeyValuePair<string, ushort>(name, machine));
            }

            table = new XmsgRemoteNames(pairs);
            return true;
        }

        /// <summary>
        /// Looks a name up.
        /// </summary>
        /// <param name="name">
        /// The name typed, in any case.
        /// </param>
        /// <param name="machine">
        /// The machine's system number when found; else 0.
        /// </param>
        /// <param name="spelling">
        /// The name as written in the table when found; else empty.
        /// </param>
        /// <returns>
        /// True when the table holds the name.
        /// </returns>
        public bool TryFind(string name, out ushort machine, out string spelling)
        {
            for (int i = 0; i < _pairs.Count; i++)
            {
                if (string.Equals(_pairs[i].Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    machine = _pairs[i].Value;
                    spelling = _pairs[i].Key;
                    return true;
                }
            }

            machine = 0;
            spelling = string.Empty;
            return false;
        }

        /// <summary>
        /// Gives the name a letter to a machine carries when the user gave only its number.
        /// </summary>
        /// <param name="machine">
        /// The machine's system number.
        /// </param>
        /// <returns>
        /// The first name the table gives the machine; with none, "D" and the number, the form the lab machines
        /// were named by hand (RIG.md lines 40-49).
        /// </returns>
        public string NameFor(ushort machine)
        {
            for (int i = 0; i < _pairs.Count; i++)
            {
                if (_pairs[i].Value == machine)
                {
                    return _pairs[i].Key;
                }
            }

            return "D" + machine.ToString(CultureInfo.InvariantCulture);
        }

        private static bool IsAllDigits(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9')
                {
                    return false;
                }
            }

            return true;
        }
    }
}
