//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Providers.FileSources
{
    /// <summary>
    /// The source kinds this package brings.
    /// </summary>
    public static class FileSourceKinds
    {
        /// <summary>
        /// Adds the local folder, FTP, FTPS, SFTP, TNFS and Econet kinds to a registry.
        /// </summary>
        /// <param name="registry">
        /// The registry.
        /// </param>
        /// <returns>
        /// The same registry.
        /// </returns>
        public static FileSourceKindRegistry AddTo(FileSourceKindRegistry registry)
        {
            registry.Add(new LocalFolderFileSourceKind());
            registry.Add(new FtpFileSourceKind(ftps: false));
            registry.Add(new FtpFileSourceKind(ftps: true));
            registry.Add(new SftpFileSourceKind());
            registry.Add(new TnfsFileSourceKind());
            registry.Add(new EconetFileSourceKind());
            registry.Add(new ZipFileSourceKind());

            // The SINTRAN machines over COSMOS; its link is a shared setting (ISharedSettingsKind).
            RetroIO.Protocols.Xmsg.Hosting.FileSources.CosmosFileSourceKinds.AddTo(registry);
            return registry;
        }
    }
}
