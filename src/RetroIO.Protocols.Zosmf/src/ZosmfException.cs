//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Net;

namespace RetroIO.Protocols.Zosmf
{
    /// <summary>
    /// What kind of failure a <see cref="ZosmfException"/> is, so a user interface can choose its words
    /// without reading HTTP status codes.
    /// </summary>
    public enum ZosmfErrorKind
    {
        /// <summary>
        /// The server answered with an error the other kinds do not cover.
        /// </summary>
        ServerError,

        /// <summary>
        /// The user name, password or token was refused (HTTP 401).
        /// </summary>
        LoginRefused,

        /// <summary>
        /// The data set, member or job does not exist (HTTP 404), or the server does not have the route.
        /// </summary>
        NotFound,

        /// <summary>
        /// The server refused the request as wrong (HTTP 400), for example JCL without a job card.
        /// </summary>
        BadRequest,

        /// <summary>
        /// The answer was not in the shape the client expected (for example not JSON where JSON was due).
        /// </summary>
        UnexpectedAnswer,
    }

    /// <summary>
    /// A failed z/OSMF request. <see cref="Exception.Message"/> is a plain sentence a user interface can
    /// show as it is; the fields carry the server's own numbers for logs and for code that must tell
    /// cases apart.
    /// </summary>
    /// <remarks>
    /// <para>
    /// mvsMF errors are JSON <c>{"rc":8,"category":6,"reason":4,"message":"Dataset not found"}</c>
    /// with status 400, 404 or 500 (measured, MVSMF.md "Measured: data sets" and "Measured: jobs").
    /// </para>
    /// <para>
    /// A 401 body is empty, JSON (<c>returnCode</c>, <c>reasonCode</c>) or the plain text
    /// "401 Unauthorized"; it is never assumed to be JSON (measured, MVSMF.md "Measured: login").
    /// </para>
    /// </remarks>
    public sealed class ZosmfException : Exception
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ZosmfException"/> class.
        /// </summary>
        /// <param name="kind">
        /// What kind of failure it is.
        /// </param>
        /// <param name="statusCode">
        /// The HTTP status of the answer, or 0 when there was no answer to read.
        /// </param>
        /// <param name="message">
        /// The plain sentence for a user.
        /// </param>
        /// <param name="serverMessage">
        /// The server's own message text, or an empty string.
        /// </param>
        /// <param name="rc">
        /// The server's <c>rc</c>, or -1 when it gave none.
        /// </param>
        /// <param name="category">
        /// The server's <c>category</c>, or -1 when it gave none.
        /// </param>
        /// <param name="reason">
        /// The server's <c>reason</c>, or -1 when it gave none.
        /// </param>
        /// <param name="body">
        /// The answer body as text, kept for logs.
        /// </param>
        public ZosmfException(ZosmfErrorKind kind, int statusCode, string message, string serverMessage, int rc, int category, int reason, string body)
            : base(message)
        {
            Kind = kind;
            StatusCode = statusCode;
            ServerMessage = serverMessage;
            Rc = rc;
            Category = category;
            Reason = reason;
            Body = body;
        }

        /// <summary>
        /// Gets what kind of failure it is.
        /// </summary>
        public ZosmfErrorKind Kind { get; }

        /// <summary>
        /// Gets the HTTP status of the answer, or 0 when there was no answer to read.
        /// </summary>
        public int StatusCode { get; }

        /// <summary>
        /// Gets the server's own message text (the JSON <c>message</c>), or an empty string.
        /// </summary>
        public string ServerMessage { get; }

        /// <summary>
        /// Gets the server's <c>rc</c>, or -1 when it gave none.
        /// </summary>
        public int Rc { get; }

        /// <summary>
        /// Gets the server's <c>category</c>, or -1 when it gave none.
        /// </summary>
        public int Category { get; }

        /// <summary>
        /// Gets the server's <c>reason</c>, or -1 when it gave none.
        /// </summary>
        public int Reason { get; }

        /// <summary>
        /// Gets the answer body as text, for logs.
        /// </summary>
        public string Body { get; }

        /// <summary>
        /// Builds the exception for an error answer: reads the JSON error fields when the body is JSON,
        /// and writes a plain sentence either way.
        /// </summary>
        /// <param name="status">
        /// The HTTP status.
        /// </param>
        /// <param name="body">
        /// The body as text; may be empty or plain text.
        /// </param>
        /// <param name="what">
        /// What was being done, in words, for the start of the sentence ("Reading HERC01.JCL(A)").
        /// </param>
        /// <returns>
        /// The exception.
        /// </returns>
        internal static ZosmfException FromAnswer(HttpStatusCode status, string body, string what)
        {
            int code = (int)status;
            ZosmfJson.ReadError(body, out int rc, out int category, out int reason, out string serverMessage);
            ZosmfErrorKind kind = code switch
            {
                401 => ZosmfErrorKind.LoginRefused,
                404 => ZosmfErrorKind.NotFound,
                400 => ZosmfErrorKind.BadRequest,
                _ => ZosmfErrorKind.ServerError,
            };

            string sentence;
            if (kind == ZosmfErrorKind.LoginRefused)
            {
                sentence = what + " failed: the user name, password or login token was refused (HTTP 401).";
            }
            else if (serverMessage.Length > 0)
            {
                sentence = what + " failed: " + serverMessage + " (HTTP " + code + ", rc " + rc + ", category " + category + ", reason " + reason + ").";
            }
            else
            {
                sentence = what + " failed: the server answered HTTP " + code + ".";
            }

            return new ZosmfException(kind, code, sentence, serverMessage, rc, category, reason, body);
        }
    }
}
