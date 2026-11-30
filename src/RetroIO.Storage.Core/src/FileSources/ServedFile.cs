//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Threading.Tasks;

namespace RetroIO.Storage.Core.FileSources
{
    /// <summary>
    /// What a file server (TNFS, Econet, the COSMOS file server) needs to serve an
    /// <see cref="IFileSource"/> directly: its paths, a wait for an answer, and a stream it may seek in.
    /// </summary>
    /// <remarks>
    /// <para><b>Paths</b></para>
    /// A server builds a path from a client's name by joining it to a folder of its own (a session
    /// root, a user folder). <see cref="Resolve"/> takes out <c>.</c> and <c>..</c> the way a host
    /// path would lose them, so a server can check the result stays inside its folder before asking
    /// the source, which refuses <c>.</c> and <c>..</c> itself.
    /// <para><b>Waiting</b></para>
    /// The servers answer one request at a time on the thread that read it, so they wait for a
    /// source's answer with <see cref="Run"/>. It waits on the task itself, which needs no
    /// synchronisation context: none of the servers runs under one, so the wait cannot deadlock.
    /// A <see cref="FileSourceException"/> becomes the .NET exception the servers already answer
    /// from, with <see cref="FileSourceException.ToIoException"/>.
    /// <para><b>Streams</b></para>
    /// A source gives a stream to read and takes a whole file to write; a server seeks and writes
    /// in place. <see cref="Open"/> copies the file into a temporary file first; the temporary file
    /// is deleted when the stream closes, and a written one is sent to the source then.
    /// </remarks>
    public static class ServedFile
    {
        /// <summary>
        /// Waits for an operation of a source.
        /// </summary>
        /// <param name="task">
        /// The operation.
        /// </param>
        /// <exception cref="FileNotFoundException">
        /// Thrown, like the other .NET exceptions of <see cref="FileSourceException.ToIoException"/>,
        /// when the source refuses the operation.
        /// </exception>
        public static void Run(Task task)
        {
            try
            {
                task.GetAwaiter().GetResult();
            }
            catch (FileSourceException e)
            {
                throw e.ToIoException();
            }
        }

        /// <summary>
        /// Waits for the answer of a source.
        /// </summary>
        /// <typeparam name="T">
        /// The kind of answer.
        /// </typeparam>
        /// <param name="task">
        /// The operation.
        /// </param>
        /// <returns>
        /// The answer.
        /// </returns>
        /// <exception cref="FileNotFoundException">
        /// Thrown, like the other .NET exceptions of <see cref="FileSourceException.ToIoException"/>,
        /// when the source refuses the operation.
        /// </exception>
        public static T Run<T>(Task<T> task)
        {
            try
            {
                return task.GetAwaiter().GetResult();
            }
            catch (FileSourceException e)
            {
                throw e.ToIoException();
            }
        }

        /// <summary>
        /// Gets one entry of a source, or null when it is not there.
        /// </summary>
        /// <param name="source">
        /// The source.
        /// </param>
        /// <param name="path">
        /// A path in the source's own form.
        /// </param>
        /// <returns>
        /// The entry, or null.
        /// </returns>
        public static FileMetadata? Entry(IFileSource source, string path) => Run(source.GetEntryAsync(path));

        /// <summary>
        /// Says whether a folder is there.
        /// </summary>
        /// <param name="source">
        /// The source.
        /// </param>
        /// <param name="path">
        /// A path in the source's own form.
        /// </param>
        /// <returns>
        /// True when the path is a folder.
        /// </returns>
        public static bool IsFolder(IFileSource source, string path)
        {
            FileMetadata? entry = Entry(source, path);
            return entry != null && entry.IsDirectory;
        }

        /// <summary>
        /// Says whether a file is there.
        /// </summary>
        /// <param name="source">
        /// The source.
        /// </param>
        /// <param name="path">
        /// A path in the source's own form.
        /// </param>
        /// <returns>
        /// True when the path is a file.
        /// </returns>
        public static bool IsFile(IFileSource source, string path)
        {
            FileMetadata? entry = Entry(source, path);
            return entry != null && !entry.IsDirectory;
        }

        /// <summary>
        /// Joins names onto a folder with <c>/</c>, without taking out <c>.</c> or <c>..</c>.
        /// </summary>
        /// <param name="folder">
        /// The folder, <c>/</c>-separated; a backslash counts as a separator.
        /// </param>
        /// <param name="names">
        /// The names or partial paths to add; empty ones are left out.
        /// </param>
        /// <returns>
        /// The joined path, starting with <c>/</c>.
        /// </returns>
        public static string Combine(string folder, params string[] names)
        {
            string combined = (folder ?? string.Empty).Replace('\\', '/').TrimEnd('/');
            for (int i = 0; i < names.Length; i++)
            {
                string segment = (names[i] ?? string.Empty).Replace('\\', '/').Trim('/');
                if (segment.Length != 0)
                {
                    combined = combined + "/" + segment;
                }
            }

            if (combined.Length == 0 || combined[0] != '/')
            {
                combined = "/" + combined;
            }

            while (combined.Contains("//", StringComparison.Ordinal))
            {
                combined = combined.Replace("//", "/", StringComparison.Ordinal);
            }

            return combined;
        }

        /// <summary>
        /// Takes <c>.</c> and <c>..</c> out of a path, as a host would.
        /// </summary>
        /// <param name="path">
        /// The path, <c>/</c>-separated; a backslash counts as a separator.
        /// </param>
        /// <returns>
        /// The path with only plain names, starting with <c>/</c>; or null when a <c>..</c> goes above
        /// the top folder.
        /// </returns>
        public static string? Resolve(string path)
        {
            string[] parts = (path ?? string.Empty).Replace('\\', '/').Split('/');
            string[] kept = new string[parts.Length];
            int count = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.Length == 0 || part == ".")
                {
                    continue;
                }

                if (part == "..")
                {
                    if (count == 0)
                    {
                        return null;
                    }

                    count--;
                    continue;
                }

                kept[count] = part;
                count++;
            }

            if (count == 0)
            {
                return "/";
            }

            return "/" + string.Join('/', kept, 0, count);
        }

        /// <summary>
        /// Joins a client's path onto a server folder and checks that the result stays inside it.
        /// </summary>
        /// <param name="root">
        /// The server folder, a path in the source.
        /// </param>
        /// <param name="requested">
        /// The path the client asked for, taken as under <paramref name="root"/>.
        /// </param>
        /// <returns>
        /// The resolved path, or null when it would be outside <paramref name="root"/>.
        /// </returns>
        public static string? Inside(string root, string requested)
        {
            string? folder = Resolve(root);
            string? full = Resolve(Combine(root, requested ?? string.Empty));
            if (folder == null || full == null)
            {
                return null;
            }

            if (folder == "/" || string.Equals(full, folder, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
            {
                return full;
            }

            return null;
        }

        /// <summary>
        /// Gives the last name of a path.
        /// </summary>
        /// <param name="path">
        /// The path.
        /// </param>
        /// <returns>
        /// The name after the last separator, or the path when it has none.
        /// </returns>
        public static string NameOf(string path)
        {
            string p = (path ?? string.Empty).Replace('\\', '/').TrimEnd('/');
            int slash = p.LastIndexOf('/');
            return slash < 0 ? p : p.Substring(slash + 1);
        }

        /// <summary>
        /// Opens a file of a source as a stream a server can seek and write in.
        /// </summary>
        /// <param name="source">
        /// The source.
        /// </param>
        /// <param name="path">
        /// The file, a path in the source.
        /// </param>
        /// <param name="mode">
        /// How to open it, as for a host file.
        /// </param>
        /// <param name="access">
        /// Read, write or both.
        /// </param>
        /// <param name="tempFolder">
        /// Where the temporary copy is kept. It is made when missing.
        /// </param>
        /// <param name="maxBytes">
        /// The largest file opened; a larger one is refused rather than half read.
        /// </param>
        /// <returns>
        /// A stream on a temporary copy. A stream that may write sends the copy to the source when
        /// it closes, and a refusal then is thrown from the close.
        /// </returns>
        /// <exception cref="FileNotFoundException">
        /// Thrown when the file must be there and is not.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the file must be new and is there.
        /// </exception>
        /// <exception cref="UnauthorizedAccessException">
        /// Thrown when the stream may write and the source is read-only.
        /// </exception>
        /// <exception cref="NotSupportedException">
        /// Thrown when the file is larger than <paramref name="maxBytes"/>.
        /// </exception>
        public static FileStream Open(IFileSource source, string path, FileMode mode, FileAccess access, string tempFolder, long maxBytes)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            Directory.CreateDirectory(tempFolder);
            bool write = access != FileAccess.Read || mode != FileMode.Open;
            FileMetadata? entry = Entry(source, path);
            if (!write)
            {
                if (entry == null || entry.IsDirectory)
                {
                    throw new FileNotFoundException("There is no file " + path + ".", path);
                }

                string readCopy = CopyOut(source, path, entry, tempFolder, maxBytes);
                return new FileStream(readCopy, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.DeleteOnClose);
            }

            // A read-only source refuses the write when the file is opened, so the server can answer the
            // client's open with the reason; sending at close would come after the client was told yes.
            if (source.Describe().IsReadOnly)
            {
                throw new UnauthorizedAccessException("The source is read-only: " + path + " cannot be written.");
            }

            if (mode == FileMode.CreateNew && entry != null)
            {
                throw new IOException("The file " + path + " is already there.");
            }

            if ((mode == FileMode.Open || mode == FileMode.Truncate) && entry == null)
            {
                throw new FileNotFoundException("There is no file " + path + ".", path);
            }

            bool keep = entry != null && !entry.IsDirectory && (mode == FileMode.Open || mode == FileMode.OpenOrCreate || mode == FileMode.Append);
            string temp = keep ? CopyOut(source, path, entry!, tempFolder, maxBytes) : NewTemp(tempFolder);
            if (!keep)
            {
                using (new FileStream(temp, FileMode.Create, FileAccess.Write))
                {
                }
            }

            return new WriteBackStream(temp, source, path, mode == FileMode.Append);
        }

        private static string NewTemp(string tempFolder) => Path.Combine(tempFolder, "source_" + Guid.NewGuid().ToString("N") + ".tmp");

        private static string CopyOut(IFileSource source, string path, FileMetadata entry, string tempFolder, long maxBytes)
        {
            if (entry.Size > maxBytes)
            {
                throw new NotSupportedException("The file " + path + " is " + entry.Size + " bytes, more than the " + maxBytes + " a server opens.");
            }

            string temp = NewTemp(tempFolder);
            Stream from = Run(source.OpenReadAsync(path));
            using (from)
            using (FileStream to = new FileStream(temp, FileMode.Create, FileAccess.Write))
            {
                // The explicit buffer size keeps CopyTo from asking the source stream for its length,
                // which some network streams cannot give.
                from.CopyTo(to, 81920);
            }

            return temp;
        }

        private static void Send(IFileSource source, string path, string temp)
        {
            using FileStream content = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.DeleteOnClose);
            Run(source.WriteAsync(path, content));
        }

        /// <summary>
        /// A temporary file that is sent to the source when it closes.
        /// </summary>
        private sealed class WriteBackStream : FileStream
        {
            private readonly IFileSource _source;
            private readonly string _path;
            private readonly string _temp;
            private bool _sent;

            public WriteBackStream(string temp, IFileSource source, string path, bool append)
                : base(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None)
            {
                _source = source;
                _path = path;
                _temp = temp;
                if (append)
                {
                    Seek(0, SeekOrigin.End);
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && !_sent)
                {
                    _sent = true;
                    Flush();
                    base.Dispose(true);

                    // The temporary file is deleted by Send, also when the source refuses the write;
                    // a refusal is then thrown to the server, never dropped.
                    Send(_source, _path, _temp);
                    return;
                }

                base.Dispose(disposing);
            }
        }
    }
}
