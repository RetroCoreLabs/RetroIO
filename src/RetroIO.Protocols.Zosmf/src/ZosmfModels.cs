//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;

namespace RetroIO.Protocols.Zosmf
{
    /// <summary>
    /// What <see cref="ZosmfClient.DiscoverAsync"/> found at an address.
    /// </summary>
    public enum ZosmfPresence
    {
        /// <summary>
        /// Nothing answered in time, or the connection was refused.
        /// </summary>
        NoAnswer,

        /// <summary>
        /// An HTTP server answered, but not as z/OSMF or mvsMF does.
        /// </summary>
        NotZosmf,

        /// <summary>
        /// The server answered 401 with <c>WWW-Authenticate: Basic</c>: mvsMF is there and wants a login
        /// before it says anything more (measured: mvsMF answers <c>/zosmf/info</c> only after a login).
        /// </summary>
        LoginRequired,

        /// <summary>
        /// The server answered <c>/zosmf/info</c> with 200 and the info object (real z/OSMF does this with
        /// no login).
        /// </summary>
        Found,
    }

    /// <summary>
    /// The result of a discovery probe.
    /// </summary>
    public sealed class ZosmfDiscovery
    {
        /// <summary>
        /// Gets what was found.
        /// </summary>
        public ZosmfPresence Presence { get; init; }

        /// <summary>
        /// Gets the realm of the Basic challenge (on mvsMF the system name, for example <c>TK5R</c>), or an
        /// empty string.
        /// </summary>
        public string Realm { get; init; } = string.Empty;

        /// <summary>
        /// Gets the info object when the server gave one, otherwise null.
        /// </summary>
        public ZosmfInfo? Info { get; init; }
    }

    /// <summary>
    /// The answer to <c>GET /zosmf/info</c>. Every field is a string on the wire (measured).
    /// </summary>
    public sealed class ZosmfInfo
    {
        /// <summary>
        /// Gets <c>zosmf_hostname</c>.
        /// </summary>
        public string Hostname { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>zosmf_port</c>.
        /// </summary>
        public string Port { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>zosmf_version</c>.
        /// </summary>
        public string Version { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>zosmf_full_version</c> (mvsMF: its own version, for example <c>1.3.0</c>).
        /// </summary>
        public string FullVersion { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>zosmf_saf_realm</c>.
        /// </summary>
        public string SafRealm { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>api_version</c>.
        /// </summary>
        public string ApiVersion { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>zos_version</c> (mvsMF: <c>MVS 3.8j</c>).
        /// </summary>
        public string ZosVersion { get; init; } = string.Empty;
    }

    /// <summary>
    /// One row of a data set list. Every field is kept as the string the server sent (measured: all of
    /// them are strings, dates are <c>yyyy/mm/dd</c> or <c>***None***</c>).
    /// </summary>
    public sealed class DataSetInfo
    {
        /// <summary>
        /// Gets <c>dsname</c>.
        /// </summary>
        public string Name { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>dsorg</c> (<c>PS</c>, <c>PO</c>, ...).
        /// </summary>
        public string Dsorg { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>recfm</c>.
        /// </summary>
        public string Recfm { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>lrecl</c> as sent.
        /// </summary>
        public string Lrecl { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>blksz</c> as sent.
        /// </summary>
        public string BlockSize { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>vol</c>.
        /// </summary>
        public string Volume { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>vols</c>.
        /// </summary>
        public string Volumes { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>dev</c>.
        /// </summary>
        public string Device { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>dsntp</c>.
        /// </summary>
        public string DsnType { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>cdate</c>, the creation date.
        /// </summary>
        public string CreationDate { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>edate</c>, the expiry date (<c>***None***</c> when unset).
        /// </summary>
        public string ExpiryDate { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>extx</c>, the number of extents.
        /// </summary>
        public string Extents { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>sizex</c>, the allocated size.
        /// </summary>
        public string Size { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>spacu</c>, the space unit.
        /// </summary>
        public string SpaceUnit { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>used</c>.
        /// </summary>
        public string Used { get; init; } = string.Empty;

        /// <summary>
        /// Gets <see cref="Lrecl"/> as a number, or 0 when it is not one.
        /// </summary>
        public int LreclValue => int.TryParse(Lrecl, out int n) ? n : 0;
    }

    /// <summary>
    /// One page of a list, with the flag that says whether more is left.
    /// </summary>
    /// <typeparam name="T">
    /// The row type.
    /// </typeparam>
    public sealed class ZosmfPage<T>
    {
        /// <summary>
        /// Gets the rows of this page.
        /// </summary>
        public IReadOnlyList<T> Items { get; init; } = new List<T>();

        /// <summary>
        /// Gets a value indicating whether the server said <c>"moreRows":true</c>. The server sends the
        /// field only when it is true; there is no total count (measured).
        /// </summary>
        public bool MoreRows { get; init; }
    }

    /// <summary>
    /// The space and format of a new data set, sent as the JSON body of
    /// <c>POST /zosmf/restfiles/ds/{name}</c> (mvsMF docs/endpoints/datasets/create.md; measured, see
    /// MVSMF.md "Measured: writing").
    /// </summary>
    public sealed class DataSetAllocation
    {
        /// <summary>
        /// Gets <c>dsorg</c>: <c>PS</c> sequential or <c>PO</c> partitioned.
        /// </summary>
        public string Dsorg { get; init; } = "PS";

        /// <summary>
        /// Gets <c>recfm</c>, for example <c>FB</c>.
        /// </summary>
        public string Recfm { get; init; } = "FB";

        /// <summary>
        /// Gets <c>lrecl</c>.
        /// </summary>
        public int Lrecl { get; init; } = 80;

        /// <summary>
        /// Gets <c>blksize</c>.
        /// </summary>
        public int BlockSize { get; init; } = 3120;

        /// <summary>
        /// Gets <c>primary</c>, in <see cref="AllocationUnit"/>.
        /// </summary>
        public int Primary { get; init; } = 1;

        /// <summary>
        /// Gets <c>secondary</c>, in <see cref="AllocationUnit"/>.
        /// </summary>
        public int Secondary { get; init; }

        /// <summary>
        /// Gets <c>dirblk</c>, the directory blocks of a partitioned data set; 0 for a sequential one.
        /// </summary>
        public int DirectoryBlocks { get; init; }

        /// <summary>
        /// Gets <c>alcunit</c>: <c>TRK</c>, <c>CYL</c> or <c>BLK</c>.
        /// </summary>
        public string AllocationUnit { get; init; } = "TRK";
    }

    /// <summary>
    /// A JES job as the job routes return it.
    /// </summary>
    public sealed class JobInfo
    {
        /// <summary>
        /// Gets <c>jobname</c>.
        /// </summary>
        public string JobName { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>jobid</c>, for example <c>JOB00045</c>.
        /// </summary>
        public string JobId { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>owner</c>.
        /// </summary>
        public string Owner { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>subsystem</c>.
        /// </summary>
        public string Subsystem { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>type</c> (<c>JOB</c>, <c>STC</c>, <c>TSU</c>).
        /// </summary>
        public string Type { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>class</c>.
        /// </summary>
        public string Class { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>status</c>: <c>INPUT</c>, <c>ACTIVE</c> or <c>OUTPUT</c>.
        /// </summary>
        public string Status { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>retcode</c>, for example <c>CC 0000</c> or <c>ABEND S806</c>, or null while the server
        /// has none (measured: null for running started tasks and for a held job).
        /// </summary>
        public string? RetCode { get; init; }

        /// <summary>
        /// Gets <c>url</c>.
        /// </summary>
        public string Url { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>files-url</c>.
        /// </summary>
        public string FilesUrl { get; init; } = string.Empty;

        /// <summary>
        /// Gets a value indicating whether the job is on the output queue (<c>status</c> is <c>OUTPUT</c>).
        /// </summary>
        public bool IsDone => Status == "OUTPUT";
    }

    /// <summary>
    /// One spool file of a job.
    /// </summary>
    public sealed class SpoolFileInfo
    {
        /// <summary>
        /// Gets <c>id</c>, the number used in the records route.
        /// </summary>
        public int Id { get; init; }

        /// <summary>
        /// Gets <c>ddname</c>, for example <c>JESMSGLG</c>.
        /// </summary>
        public string DdName { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>stepname</c>.
        /// </summary>
        public string StepName { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>procstep</c>, or null (measured: null for the JES2 files).
        /// </summary>
        public string? ProcStep { get; init; }

        /// <summary>
        /// Gets <c>class</c>.
        /// </summary>
        public string Class { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>recfm</c>.
        /// </summary>
        public string Recfm { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>lrecl</c> (a number on the wire, measured).
        /// </summary>
        public int Lrecl { get; init; }

        /// <summary>
        /// Gets <c>byte-count</c>, or null (measured: always null on mvsMF 1.3.0).
        /// </summary>
        public long? ByteCount { get; init; }

        /// <summary>
        /// Gets <c>record-count</c>, or null.
        /// </summary>
        public long? RecordCount { get; init; }

        /// <summary>
        /// Gets <c>records-url</c>.
        /// </summary>
        public string RecordsUrl { get; init; } = string.Empty;
    }

    /// <summary>
    /// The answer to a cancel or a purge: <c>{"jobid", "message", "original-jobid", "jobname", "owner",
    /// "status"}</c> (purge measured; cancel from mvsMF docs/endpoints/jobs/cancel.md).
    /// </summary>
    public sealed class JobFeedback
    {
        /// <summary>
        /// Gets <c>jobname</c>.
        /// </summary>
        public string JobName { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>jobid</c>.
        /// </summary>
        public string JobId { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>owner</c>; may be empty (mvsMF docs: a job purged before JES2 recorded its owner).
        /// </summary>
        public string Owner { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>message</c>. On a purge, <c>Request was successful.</c> means the job is gone; mvsMF
        /// says otherwise when JES2 only marked it for purge (docs/endpoints/jobs/purge.md).
        /// </summary>
        public string Message { get; init; } = string.Empty;

        /// <summary>
        /// Gets <c>status</c>, 0 when the request was taken.
        /// </summary>
        public int Status { get; init; }
    }
}
