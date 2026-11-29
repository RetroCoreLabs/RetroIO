//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;

namespace RetroIO.Storage.Core.FileSources
{
    /// <summary>
    /// The connection settings most server kinds share, written once, and the one way to read the
    /// values a program passes to <see cref="IFileSourceKind.OpenAsync"/>.
    /// </summary>
    public static class ConnectionSettings
    {
        /// <summary>
        /// The id of the host name or address.
        /// </summary>
        public const string HostId = "host";

        /// <summary>
        /// The id of the port.
        /// </summary>
        public const string PortId = "port";

        /// <summary>
        /// The id of the user name.
        /// </summary>
        public const string UserId = "user";

        /// <summary>
        /// The id of the password.
        /// </summary>
        public const string PasswordId = "password";

        /// <summary>
        /// The id of the folder on the server that becomes the root of the source.
        /// </summary>
        public const string PathId = "path";

        /// <summary>
        /// The id of the read-only flag.
        /// </summary>
        public const string ReadOnlyId = "read_only";

        /// <summary>
        /// Gives the host setting.
        /// </summary>
        /// <returns>
        /// The description.
        /// </returns>
        public static OptionDescription Host()
        {
            return new OptionDescription
            {
                Id = HostId,
                Label = "Host",
                Description = "The server's name or IP address.",
                Kind = OptionKind.Text,
                MinLength = 1,
                MaxLength = 253,
                PrintableAsciiOnly = true,
                ForbiddenCharacters = " /\\@",
            };
        }

        /// <summary>
        /// Gives the port setting.
        /// </summary>
        /// <param name="defaultPort">
        /// The protocol's usual port.
        /// </param>
        /// <returns>
        /// The description.
        /// </returns>
        public static OptionDescription Port(int defaultPort)
        {
            return new OptionDescription
            {
                Id = PortId,
                Label = "Port",
                Description = "The TCP port; the protocol's usual one is " + defaultPort.ToString(CultureInfo.InvariantCulture) + ".",
                Kind = OptionKind.Number,
                Default = defaultPort.ToString(CultureInfo.InvariantCulture),
                Minimum = 1,
                Maximum = 65535,
            };
        }

        /// <summary>
        /// Gives the user-name setting.
        /// </summary>
        /// <param name="defaultUser">
        /// The user when none is given, such as <c>anonymous</c>; empty for none.
        /// </param>
        /// <returns>
        /// The description.
        /// </returns>
        public static OptionDescription User(string defaultUser)
        {
            return new OptionDescription
            {
                Id = UserId,
                Label = "User",
                Description = defaultUser.Length > 0 ? "The user name; empty logs in as " + defaultUser + "." : "The user name.",
                Kind = OptionKind.Text,
                Default = defaultUser,
                MaxLength = 128,
            };
        }

        /// <summary>
        /// Gives the password setting, marked secret.
        /// </summary>
        /// <returns>
        /// The description.
        /// </returns>
        public static OptionDescription Password()
        {
            return new OptionDescription
            {
                Id = PasswordId,
                Label = "Password",
                Description = "The password; never saved.",
                Kind = OptionKind.Text,
                MaxLength = 256,
                Secret = true,
            };
        }

        /// <summary>
        /// Gives the server-folder setting.
        /// </summary>
        /// <returns>
        /// The description.
        /// </returns>
        public static OptionDescription Path()
        {
            return new OptionDescription
            {
                Id = PathId,
                Label = "Folder",
                Description = "The folder on the server shown as the top; / for the server's own top.",
                Kind = OptionKind.Text,
                Default = "/",
                MaxLength = 1024,
            };
        }

        /// <summary>
        /// Gives the read-only setting.
        /// </summary>
        /// <returns>
        /// The description.
        /// </returns>
        public static OptionDescription ReadOnly()
        {
            return new OptionDescription
            {
                Id = ReadOnlyId,
                Label = "Read-only",
                Description = "Open without changing anything: writes, deletes and renames are refused.",
                Kind = OptionKind.Flag,
                Default = "false",
            };
        }

        /// <summary>
        /// Checks every given value against its description and fills in the defaults.
        /// </summary>
        /// <param name="descriptions">
        /// The kind's connection options.
        /// </param>
        /// <param name="given">
        /// The values a program passed.
        /// </param>
        /// <returns>
        /// One value for every option that is shown (see <see cref="OptionDescription.IsShown"/>): the
        /// given one or its default. An option hidden by its choice is neither checked nor returned.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown with <see cref="FileSourceError.InvalidValue"/> for an unknown option or a value
        /// its check refuses.
        /// </exception>
        public static Dictionary<string, string> Resolve(IReadOnlyList<OptionDescription> descriptions, IReadOnlyDictionary<string, string> given)
        {
            ArgumentNullException.ThrowIfNull(given);
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.Ordinal);
            using (IEnumerator<KeyValuePair<string, string>> e = given.GetEnumerator())
            {
                while (e.MoveNext())
                {
                    if (Find(descriptions, e.Current.Key) == null)
                    {
                        throw new FileSourceException(FileSourceError.InvalidValue, string.Empty, "No connection setting '" + e.Current.Key + "'.");
                    }
                }
            }

            for (int i = 0; i < descriptions.Count; i++)
            {
                OptionDescription d = descriptions[i];

                // An option under a choice that does not show it is neither checked nor returned:
                // its value would mean nothing (OptionDescription.ShownWhenId). The choices come
                // first in the list, so the values they are judged by are already resolved.
                if (d.ShownWhenId.Length != 0 && !d.IsShown(descriptions, values))
                {
                    continue;
                }

                string value = given.TryGetValue(d.Id, out string? v) && v != null ? v : d.Default;
                string? problem = d.Check(value);
                if (problem != null)
                {
                    throw new FileSourceException(FileSourceError.InvalidValue, string.Empty, problem);
                }

                values[d.Id] = value;
            }

            return values;
        }

        private static OptionDescription? Find(IReadOnlyList<OptionDescription> descriptions, string id)
        {
            for (int i = 0; i < descriptions.Count; i++)
            {
                if (descriptions[i].Id == id)
                {
                    return descriptions[i];
                }
            }

            return null;
        }
    }
}
