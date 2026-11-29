//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Threading.Tasks;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Providers.FileSources
{
    /// <summary>
    /// Calls an <see cref="IFileSource"/> for one of the old volume providers, which promise .NET
    /// exceptions (file not found, access denied) rather than <see cref="FileSourceException"/>.
    /// </summary>
    /// <remarks>
    /// Goes when the old providers go (FILE-SOURCES.md, step 6).
    /// </remarks>
    internal static class LegacyCalls
    {
        /// <summary>
        /// Runs a call and waits for it.
        /// </summary>
        /// <typeparam name="T">
        /// What the call gives.
        /// </typeparam>
        /// <param name="call">
        /// The call.
        /// </param>
        /// <returns>
        /// What it gave.
        /// </returns>
        public static T Wait<T>(Func<Task<T>> call)
        {
            try
            {
                return call().GetAwaiter().GetResult();
            }
            catch (FileSourceException e)
            {
                throw e.ToIoException();
            }
        }

        /// <summary>
        /// Runs a call that gives nothing and waits for it.
        /// </summary>
        /// <param name="call">
        /// The call.
        /// </param>
        public static void Wait(Func<Task> call)
        {
            try
            {
                call().GetAwaiter().GetResult();
            }
            catch (FileSourceException e)
            {
                throw e.ToIoException();
            }
        }

        /// <summary>
        /// Runs a call.
        /// </summary>
        /// <typeparam name="T">
        /// What the call gives.
        /// </typeparam>
        /// <param name="call">
        /// The call.
        /// </param>
        /// <returns>
        /// What it gave.
        /// </returns>
        public static async Task<T> Await<T>(Func<Task<T>> call)
        {
            try
            {
                return await call().ConfigureAwait(false);
            }
            catch (FileSourceException e)
            {
                throw e.ToIoException();
            }
        }

        /// <summary>
        /// Runs a call that gives nothing.
        /// </summary>
        /// <param name="call">
        /// The call.
        /// </param>
        /// <returns>
        /// A task that ends with it.
        /// </returns>
        public static async Task Await(Func<Task> call)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (FileSourceException e)
            {
                throw e.ToIoException();
            }
        }
    }
}
