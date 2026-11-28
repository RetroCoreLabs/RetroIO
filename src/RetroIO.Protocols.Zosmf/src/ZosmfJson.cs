//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Text.Json;

namespace RetroIO.Protocols.Zosmf
{
    /// <summary>
    /// Reads the JSON answers of the z/OSMF routes by hand with <see cref="JsonDocument"/>, so a field
    /// that is a string on one server and a number on another, or null, never throws.
    /// </summary>
    internal static class ZosmfJson
    {
        /// <summary>
        /// Reads a property as text: a string as it is, a number as its digits, null or missing as the
        /// fallback.
        /// </summary>
        /// <param name="element">
        /// The object.
        /// </param>
        /// <param name="name">
        /// The property name.
        /// </param>
        /// <param name="fallback">
        /// What to return when the property is missing or null.
        /// </param>
        /// <returns>
        /// The text.
        /// </returns>
        internal static string Text(JsonElement element, string name, string fallback = "")
        {
            if (!element.TryGetProperty(name, out JsonElement value))
            {
                return fallback;
            }

            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? fallback,
                JsonValueKind.Number => value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => fallback,
            };
        }

        /// <summary>
        /// Reads a property as text, or null when it is missing or JSON null (<c>retcode</c>,
        /// <c>procstep</c>).
        /// </summary>
        /// <param name="element">
        /// The object.
        /// </param>
        /// <param name="name">
        /// The property name.
        /// </param>
        /// <returns>
        /// The text, or null.
        /// </returns>
        internal static string? TextOrNull(JsonElement element, string name)
        {
            if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
            {
                return null;
            }

            return Text(element, name);
        }

        /// <summary>
        /// Reads a property as a number, from a JSON number or a string of digits; null when missing,
        /// null or not a number.
        /// </summary>
        /// <param name="element">
        /// The object.
        /// </param>
        /// <param name="name">
        /// The property name.
        /// </param>
        /// <returns>
        /// The number, or null.
        /// </returns>
        internal static long? Number(JsonElement element, string name)
        {
            if (!element.TryGetProperty(name, out JsonElement value))
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long n))
            {
                return n;
            }

            if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out long s))
            {
                return s;
            }

            return null;
        }

        /// <summary>
        /// Reads the error fields <c>rc</c>, <c>category</c>, <c>reason</c> and <c>message</c>, and the
        /// login failure fields <c>returnCode</c> and <c>reasonCode</c>. A body that is empty or not JSON
        /// (the plain-text 401) gives -1 and an empty message; it never throws.
        /// </summary>
        /// <param name="body">
        /// The answer body.
        /// </param>
        /// <param name="rc">
        /// The <c>rc</c> (or <c>returnCode</c>), or -1.
        /// </param>
        /// <param name="category">
        /// The <c>category</c>, or -1.
        /// </param>
        /// <param name="reason">
        /// The <c>reason</c> (or <c>reasonCode</c>), or -1.
        /// </param>
        /// <param name="message">
        /// The <c>message</c>, or an empty string.
        /// </param>
        internal static void ReadError(string body, out int rc, out int category, out int reason, out string message)
        {
            rc = -1;
            category = -1;
            reason = -1;
            message = string.Empty;
            string trimmed = body.TrimStart();
            if (trimmed.Length == 0 || trimmed[0] != '{')
            {
                return;
            }

            try
            {
                using JsonDocument json = JsonDocument.Parse(body);
                JsonElement root = json.RootElement;
                rc = (int)(Number(root, "rc") ?? Number(root, "returnCode") ?? -1);
                category = (int)(Number(root, "category") ?? -1);
                reason = (int)(Number(root, "reason") ?? Number(root, "reasonCode") ?? -1);
                message = Text(root, "message");
            }
            catch (JsonException)
            {
                // Not JSON after all: the plain-text answer stays as the body of the exception, and
                // the numbers stay -1. This is reporting, not hiding: the caller still gets the error.
                rc = -1;
            }
        }

        /// <summary>
        /// Parses <c>/zosmf/info</c>.
        /// </summary>
        /// <param name="root">
        /// The info object.
        /// </param>
        /// <returns>
        /// The info.
        /// </returns>
        internal static ZosmfInfo Info(JsonElement root)
        {
            return new ZosmfInfo
            {
                Hostname = Text(root, "zosmf_hostname"),
                Port = Text(root, "zosmf_port"),
                Version = Text(root, "zosmf_version"),
                FullVersion = Text(root, "zosmf_full_version"),
                SafRealm = Text(root, "zosmf_saf_realm"),
                ApiVersion = Text(root, "api_version"),
                ZosVersion = Text(root, "zos_version"),
            };
        }

        /// <summary>
        /// Parses one data set list row.
        /// </summary>
        /// <param name="item">
        /// The row.
        /// </param>
        /// <returns>
        /// The data set.
        /// </returns>
        internal static DataSetInfo DataSet(JsonElement item)
        {
            return new DataSetInfo
            {
                Name = Text(item, "dsname"),
                Dsorg = Text(item, "dsorg"),
                Recfm = Text(item, "recfm"),
                Lrecl = Text(item, "lrecl"),
                BlockSize = Text(item, "blksz"),
                Volume = Text(item, "vol"),
                Volumes = Text(item, "vols"),
                Device = Text(item, "dev"),
                DsnType = Text(item, "dsntp"),
                CreationDate = Text(item, "cdate"),
                ExpiryDate = Text(item, "edate"),
                Extents = Text(item, "extx"),
                Size = Text(item, "sizex"),
                SpaceUnit = Text(item, "spacu"),
                Used = Text(item, "used"),
            };
        }

        /// <summary>
        /// Parses a job object.
        /// </summary>
        /// <param name="item">
        /// The job.
        /// </param>
        /// <returns>
        /// The job.
        /// </returns>
        internal static JobInfo Job(JsonElement item)
        {
            return new JobInfo
            {
                JobName = Text(item, "jobname"),
                JobId = Text(item, "jobid"),
                Owner = Text(item, "owner"),
                Subsystem = Text(item, "subsystem"),
                Type = Text(item, "type"),
                Class = Text(item, "class"),
                Status = Text(item, "status"),
                RetCode = TextOrNull(item, "retcode"),
                Url = Text(item, "url"),
                FilesUrl = Text(item, "files-url"),
            };
        }

        /// <summary>
        /// Parses one spool file entry.
        /// </summary>
        /// <param name="item">
        /// The entry.
        /// </param>
        /// <returns>
        /// The spool file.
        /// </returns>
        internal static SpoolFileInfo SpoolFile(JsonElement item)
        {
            return new SpoolFileInfo
            {
                Id = (int)(Number(item, "id") ?? 0),
                DdName = Text(item, "ddname"),
                StepName = Text(item, "stepname"),
                ProcStep = TextOrNull(item, "procstep"),
                Class = Text(item, "class"),
                Recfm = Text(item, "recfm"),
                Lrecl = (int)(Number(item, "lrecl") ?? 0),
                ByteCount = Number(item, "byte-count"),
                RecordCount = Number(item, "record-count"),
                RecordsUrl = Text(item, "records-url"),
            };
        }

        /// <summary>
        /// Parses the answer to a cancel or purge.
        /// </summary>
        /// <param name="root">
        /// The object.
        /// </param>
        /// <returns>
        /// The feedback.
        /// </returns>
        internal static JobFeedback Feedback(JsonElement root)
        {
            return new JobFeedback
            {
                JobName = Text(root, "jobname"),
                JobId = Text(root, "jobid"),
                Owner = Text(root, "owner"),
                Message = Text(root, "message"),
                Status = (int)(Number(root, "status") ?? 0),
            };
        }

        /// <summary>
        /// Reads the <c>items</c> array of a list answer through a row parser, and the <c>moreRows</c> flag.
        /// </summary>
        /// <typeparam name="T">
        /// The row type.
        /// </typeparam>
        /// <param name="root">
        /// The list object.
        /// </param>
        /// <param name="parse">
        /// The row parser.
        /// </param>
        /// <returns>
        /// The page.
        /// </returns>
        internal static ZosmfPage<T> Page<T>(JsonElement root, Func<JsonElement, T> parse)
        {
            var items = new List<T>();
            if (root.TryGetProperty("items", out JsonElement array) && array.ValueKind == JsonValueKind.Array)
            {
                int count = array.GetArrayLength();
                for (int i = 0; i < count; i++)
                {
                    items.Add(parse(array[i]));
                }
            }

            bool more = root.TryGetProperty("moreRows", out JsonElement m) && m.ValueKind == JsonValueKind.True;
            return new ZosmfPage<T> { Items = items, MoreRows = more };
        }
    }
}
