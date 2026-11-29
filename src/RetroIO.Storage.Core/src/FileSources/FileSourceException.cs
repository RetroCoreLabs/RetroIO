//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Storage.Core.FileSources
{
    /// <summary>
    /// Why an operation on an <see cref="IFileSource"/> failed, as a program can act on it.
    /// </summary>
    public enum FileSourceError
    {
        /// <summary>
        /// Something else; the message says what.
        /// </summary>
        Other = 0,

        /// <summary>
        /// The file or folder is not there.
        /// </summary>
        NotFound,

        /// <summary>
        /// A file or folder of that name is already there.
        /// </summary>
        AlreadyExists,

        /// <summary>
        /// The source, or the file, is read-only.
        /// </summary>
        ReadOnly,

        /// <summary>
        /// The source cannot do this at all (see <see cref="FileSourceDescription.Abilities"/>).
        /// </summary>
        NotSupported,

        /// <summary>
        /// The disk, the directory or the server's space is full.
        /// </summary>
        Full,

        /// <summary>
        /// The server or the disk refused access to this user.
        /// </summary>
        AccessDenied,

        /// <summary>
        /// The file is protected and needs a password.
        /// </summary>
        PasswordNeeded,

        /// <summary>
        /// A name, a path or a value is not allowed by the source.
        /// </summary>
        InvalidValue,

        /// <summary>
        /// The connection or the protocol failed.
        /// </summary>
        Protocol,

        /// <summary>
        /// The server refused to log in the user: no such user, or a wrong or missing password.
        /// </summary>
        /// <remarks>
        /// Separate from <see cref="AccessDenied"/>, which is a logged-in user refused one file or
        /// folder: on this error a program asks for a user name and a password and tries again.
        /// The source's message and <see cref="FileSourceException.SourceCode"/> say which refusal.
        /// </remarks>
        LoginRefused,
    }

    /// <summary>
    /// The one exception an <see cref="IFileSource"/> throws.
    /// </summary>
    /// <remarks>
    /// It carries a reason a program can act on (<see cref="Error"/>), the path, and the source's
    /// own message and code for showing to the user (for example a SINTRAN error number). The
    /// exception that caused it is kept as <see cref="Exception.InnerException"/>.
    /// </remarks>
    public sealed class FileSourceException : Exception
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="FileSourceException"/> class.
        /// </summary>
        /// <param name="error">
        /// Why it failed.
        /// </param>
        /// <param name="path">
        /// The path inside the source, or empty when the failure is not about one path.
        /// </param>
        /// <param name="message">
        /// The message to show.
        /// </param>
        /// <param name="sourceCode">
        /// The source's own error code, or null when it has none.
        /// </param>
        /// <param name="innerException">
        /// The exception that caused this one, or null.
        /// </param>
        public FileSourceException(FileSourceError error, string path, string message, int? sourceCode = null, Exception? innerException = null)
            : base(message, innerException)
        {
            Error = error;
            Path = path ?? string.Empty;
            SourceCode = sourceCode;
        }

        /// <summary>
        /// Gets why the operation failed.
        /// </summary>
        public FileSourceError Error { get; }

        /// <summary>
        /// Gets the path inside the source, or empty.
        /// </summary>
        public string Path { get; }

        /// <summary>
        /// Gets the source's own error code (for example a SINTRAN error number), or null.
        /// </summary>
        public int? SourceCode { get; }

        /// <summary>
        /// Gives the .NET exception the older storage interfaces promise for this failure
        /// (callers written on <c>IFileSystemBackend</c>, such as the file servers, pick their answer by exception type), with this
        /// one kept inside.
        /// </summary>
        /// <returns>
        /// A file-not-found, access, not-supported, argument or I/O exception.
        /// </returns>
        public Exception ToIoException()
        {
            switch (Error)
            {
                case FileSourceError.NotFound:
                    return new System.IO.FileNotFoundException(Message, Path, this);
                case FileSourceError.ReadOnly:
                case FileSourceError.AccessDenied:
                case FileSourceError.PasswordNeeded:
                case FileSourceError.LoginRefused:
                    return new UnauthorizedAccessException(Message, this);
                case FileSourceError.NotSupported:
                    return new NotSupportedException(Message, this);
                case FileSourceError.InvalidValue:
                    return new ArgumentException(Message, this);
                default:
                    return new System.IO.IOException(Message, this);
            }
        }
    }
}
