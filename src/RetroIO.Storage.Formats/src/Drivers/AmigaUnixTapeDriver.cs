//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Globalization;
using System.IO;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Reads a copy of the install tape of Amiga Unix through its file <c>index.tape</c>. Each tape file is a folder with the files
    /// of its archive, in the order of the tape.
    /// </summary>
    /// <remarks>
    /// The tape files are beside <c>index.tape</c>, so the driver must be told where that is before it is mounted. A tape file is
    /// read when its folder is opened; <see cref="GetVolumeInfo"/> says for each what was found.
    /// </remarks>
    public sealed class AmigaUnixTapeDriver : UnixTreeDriver, IImagePathReceiver, IVolumeInfoProvider
    {
        private AmigaUnixTape? _tape;
        private string? _folder;

        /// <summary>
        /// Gets the text AMIX-TAPE.
        /// </summary>
        public override string FileSystemType => "AMIX-TAPE";

        /// <summary>
        /// Gets a warning when a tape file that was opened is damaged or not there, otherwise an empty string.
        /// </summary>
        public override string VolumeLabel
        {
            get
            {
                for (int i = 0; _tape != null && i < _tape.Parts.Count; i++)
                {
                    if (_tape.Parts[i].IsDamaged)
                    {
                        return "DAMAGED, NOT ALL FILES";
                    }
                }

                return string.Empty;
            }
        }

        /// <inheritdoc/>
        public override DriverCapabilities Capabilities => base.Capabilities | DriverCapabilities.VolumeLabel;

        /// <inheritdoc/>
        public void SetImagePath(string imagePath) => _folder = Path.GetDirectoryName(Path.GetFullPath(imagePath));

        /// <inheritdoc/>
        public VolumeInfo? GetVolumeInfo()
        {
            if (_tape == null)
            {
                return null;
            }

            VolumeInfo info = new VolumeInfo { FileSystemType = FileSystemType, VolumeLabel = VolumeLabel, IsReadOnly = true };
            VolumeInfoSection section = info.AddSection("Tape files");
            for (int i = 0; i < _tape.Parts.Count; i++)
            {
                section.Add((i + 1).ToString(CultureInfo.InvariantCulture) + ". " + _tape.Parts[i].Name, _tape.Parts[i].State);
            }

            return info;
        }

        /// <inheritdoc/>
        private protected override TreeNode Load(Stream image)
        {
            Close();
            _tape = new AmigaUnixTape(image, _folder ?? throw new InvalidOperationException("SetImagePath must be called first: the tape files are beside " + AmigaUnixTape.IndexName));
            return _tape.Root;
        }

        /// <inheritdoc/>
        private protected override void Close()
        {
            _tape?.Dispose();
            _tape = null;
        }
    }
}
