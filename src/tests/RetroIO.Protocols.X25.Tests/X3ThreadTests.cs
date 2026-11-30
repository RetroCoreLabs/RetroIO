//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using RetroIO.Protocols.X25.Protocols;

namespace RetroIO.Protocols.X25.Tests
{
    /// <summary>
    /// One PAD's X.3 table is used from two threads: the terminal's (a clear puts the table back as it was before
    /// the call) and the X.25 side's (an X.29 set from the host).
    /// </summary>
    [TestFixture]
    public class X3ThreadTests
    {
        /// <summary>
        /// The table put back on one thread while parameters are set on another stays whole and never throws.
        /// GitHub run 46422218791 (XotPeerTests.OldStyle_ClientAndServerEntries_StillWork) threw "Operations that change
        /// non-concurrent collections must have exclusive access" from LoadAll while the table had no lock.
        /// </summary>
        [Test]
        public void LoadAll_WhileAnotherThreadSetsParameters_NeverCorruptsTheTable()
        {
            X3 x3 = new X3();
            Dictionary<byte, byte> saved = x3.GetAllParameters();
            Exception? setterError = null;
            int stop = 0;

            Thread setter = new Thread(() =>
            {
                try
                {
                    while (Volatile.Read(ref stop) == 0)
                    {
                        x3.SetParameter(X3.ParameterNumber.ECHO, 0);
                        x3.SetParameter(X3.ParameterNumber.ECHO, 1);
                    }
                }
                catch (Exception ex)
                {
                    setterError = ex;
                }
            });
            setter.Start();

            try
            {
                for (int i = 0; i < 200000 && setterError == null; i++)
                {
                    x3.LoadAll(saved);
                }
            }
            finally
            {
                Volatile.Write(ref stop, 1);
                setter.Join();
            }

            Assert.That(setterError, Is.Null);
            Assert.That(x3.GetAllParameters().Count, Is.EqualTo(saved.Count), "every parameter is still in the table");
        }
    }
}
