//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Storage.Ckd
{
    /// <summary>
    /// The shape of one IBM count-key-data disk model: how many cylinders and heads it has, and how
    /// many data bytes fit on one of its tracks.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The numbers come from <see cref="CkdDeviceTable"/>, which names the document each row was
    /// taken from. The image file track size (<see cref="ImageTrackSize"/>) is not an IBM number: it
    /// is the fixed slot one track takes in an image file, worked out the way the image format does
    /// it (see <see cref="ImageTrackSizeFor"/>).
    /// </para>
    /// </remarks>
    public sealed class CkdDeviceGeometry
    {
        /// <summary>
        /// Size of the track header (home address) stored at the start of every track image: 1 byte bin/compression, 2 bytes cylinder, 2 bytes head.
        /// </summary>
        public const int TrackHeaderSize = 5;

        /// <summary>
        /// Size of the count field of a record in a track image: CC HH R KL DL (2+2+1+1+2 bytes).
        /// </summary>
        public const int CountSize = 8;

        /// <summary>
        /// Data length of record 0 on a track, always 8 bytes on these devices.
        /// </summary>
        public const int Record0DataLength = 8;

        /// <summary>
        /// Creates a geometry entry.
        /// </summary>
        /// <param name="name">
        /// Model name, for example "3390-3".
        /// </param>
        /// <param name="deviceType">
        /// Device type number, for example 0x3390.
        /// </param>
        /// <param name="model">
        /// IBM model byte the control unit reports for this model.
        /// </param>
        /// <param name="cylinders">
        /// Number of primary (user) cylinders.
        /// </param>
        /// <param name="alternateCylinders">
        /// Number of alternate cylinders.
        /// </param>
        /// <param name="heads">
        /// Tracks (heads) per cylinder.
        /// </param>
        /// <param name="maxRecord1DataLength">
        /// Largest data length one record 1 can have on a track (the track capacity for a single record).
        /// </param>
        /// <param name="controlUnit">
        /// Control unit the device is normally attached to, for example "3990".
        /// </param>
        /// <param name="source">
        /// Document the row was taken from.
        /// </param>
        public CkdDeviceGeometry(string name, ushort deviceType, byte model, int cylinders, int alternateCylinders,
                                 int heads, int maxRecord1DataLength, string controlUnit, string source)
        {
            Name = name;
            DeviceType = deviceType;
            Model = model;
            Cylinders = cylinders;
            AlternateCylinders = alternateCylinders;
            Heads = heads;
            MaxRecord1DataLength = maxRecord1DataLength;
            ControlUnit = controlUnit;
            Source = source;
            ImageTrackSize = ImageTrackSizeFor(maxRecord1DataLength);
        }

        /// <summary>
        /// Model name, for example "3390-3".
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Device type number, for example 0x3390.
        /// </summary>
        public ushort DeviceType { get; }

        /// <summary>
        /// Low byte of <see cref="DeviceType"/>, as stored in the image file header (0x90 for a 3390).
        /// </summary>
        public byte DeviceTypeLowByte => (byte)(DeviceType & 0xFF);

        /// <summary>
        /// IBM model byte reported by the control unit for this model.
        /// </summary>
        public byte Model { get; }

        /// <summary>
        /// Number of primary (user) cylinders.
        /// </summary>
        public int Cylinders { get; }

        /// <summary>
        /// Number of alternate cylinders.
        /// </summary>
        public int AlternateCylinders { get; }

        /// <summary>
        /// Tracks (heads) per cylinder.
        /// </summary>
        public int Heads { get; }

        /// <summary>
        /// Largest data length of a single record 1 on a track (the track capacity in data bytes).
        /// </summary>
        public int MaxRecord1DataLength { get; }

        /// <summary>
        /// Control unit the device is normally attached to.
        /// </summary>
        public string ControlUnit { get; }

        /// <summary>
        /// Document the numbers were taken from.
        /// </summary>
        public string Source { get; }

        /// <summary>
        /// Bytes one track takes in an image file (see <see cref="ImageTrackSizeFor"/>).
        /// </summary>
        public int ImageTrackSize { get; }

        /// <summary>
        /// Works out the image file slot size for one track.
        /// </summary>
        /// <param name="maxRecord1DataLength">
        /// Largest record 1 data length of the device.
        /// </param>
        /// <returns>
        /// Track header (5) + R0 count and data (8 + 8) + R1 count (8) + the largest R1 data + the
        /// end-of-track marker (8), rounded up to a multiple of 512. This is the rule the image
        /// format's own create tool uses (the image format description, "CKD DASD image file
        /// track size"); for a 3390 it gives 56832 (0xDE00), which is the value read back from the
        /// header of the real TK5 3390 volumes.
        /// </returns>
        public static int ImageTrackSizeFor(int maxRecord1DataLength)
        {
            int size = TrackHeaderSize + CountSize + Record0DataLength + CountSize + maxRecord1DataLength + CountSize;
            return (size + 511) & ~511;
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return Name + " (" + Cylinders.ToString(System.Globalization.CultureInfo.InvariantCulture) + " cyl x "
                + Heads.ToString(System.Globalization.CultureInfo.InvariantCulture) + " heads, "
                + MaxRecord1DataLength.ToString(System.Globalization.CultureInfo.InvariantCulture) + " bytes/track)";
        }

        /// <summary>
        /// Throws when a value is out of range for this device.
        /// </summary>
        /// <param name="cylinder">
        /// Cylinder number.
        /// </param>
        /// <param name="head">
        /// Head number.
        /// </param>
        /// <param name="imageCylinders">
        /// Number of cylinders the image holds.
        /// </param>
        internal void CheckAddress(int cylinder, int head, int imageCylinders)
        {
            if ((uint)cylinder >= (uint)imageCylinders)
            {
                throw new ArgumentOutOfRangeException(nameof(cylinder), cylinder, "Cylinder is outside the image (0.." + (imageCylinders - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ").");
            }
            if ((uint)head >= (uint)Heads)
            {
                throw new ArgumentOutOfRangeException(nameof(head), head, "Head is outside the device (0.." + (Heads - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ").");
            }
        }
    }
}
