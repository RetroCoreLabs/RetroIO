@echo off
rem Where the tests find the disk images and tools that are not in git.
rem
rem Copy this file to test-env.local.bat in the same folder (that name is in .gitignore, so it
rem never reaches GitHub), put the folders of YOUR machine in it, and run it in the console you
rem run the tests from:
rem
rem     src\eng\test-env.local.bat
rem     dotnet test src\RetroIO.slnx -nodeReuse:false
rem
rem It sets the variables for that console only; nothing is changed in Windows.
rem A variable left empty makes the tests that need it skip, with a message naming the variable.
rem The downloaded test set (src\eng\fetch-test-images) needs no variable.

rem Personal test-image collection: folders d81, dsk, vdk, img, ndfs, ...
set RETROIO_TEST_IMAGES=

rem Dragon and CoCo images: folders vdk, dsk and dmk
set RETROIO_DRAGON_TEST_IMAGES=

rem Real ND and Sun hard-disk images: sun2-sunos-3.2.img, SUN2.img, 1325.img
set RETROIO_HDD_IMAGES=

rem 2.11BSD images taken from tape: the folder holding 1.FromTape and 1b.FromTape
set RETROIO_BSD_IMAGES=

rem Loose disk images: 211bsd.img, sun2-s2.0-disk.img
set RETROIO_LOOSE_IMAGES=

rem The NDIX source tree (holds rootfs_mkproto.img and the other NDIX filesystem images)
set RETROIO_NDIX_DIR=

rem The VICE c1541 program (full path to c1541.exe)
set C1541=

rem xdftool of amitools (rdbtool and xdfscan are looked for beside it), checks Amiga disks
set XDFTOOL=

rem d64-fsck of the Python package d64, checks Commodore disks
set D64_FSCK=

rem GNU parted, reads the partition table of Atari hard disks
set PARTED=

rem mtools and fsck.fat of dosfstools, use and check PC disks
set MTOOLS=
set FSCK_FAT=

rem Hst Imager (hst.imager), reads and writes Amiga hard disks
set HST_IMAGER=

rem The FS-UAE emulator, starts an Amiga from disks made by the tests. Linux with xvfb-run only.
set FS_UAE=

rem The Atari ST emulator Hatari, its program hmsa, and the free EmuTOS for an STE (256 KB) that it starts with
set HATARI=
set HMSA=
set EMUTOS=

rem A folder with .stx images of real Atari ST disks
set STX_DISKS=

rem A folder with .g64 images of Commodore 1541 disks, also in folders inside it
set G64_DISKS=

rem Amiga Unix: folders 1.1, 2.01, 2.03 and 2.1 with amix-VERSION-boot.adf, amix-VERSION-root.adf and tape
set AMIGA_UNIX=

rem A folder with .lha files, for example WHDLoad installs
set LHA_ARCHIVES=

rem A folder with .lzx files
set LZX_ARCHIVES=

rem The x25emu folder as WSL sees it (a Linux path), for the CrossEnvLive tests
set X25EMU_DIR=

rem Tests that run against the live D100 machine (CosmosFileSourceLiveTests): the names of the test
rem methods to run, separated by semicolons. Leave it empty: they write and delete files on D100.
rem Example: set RETROIO_RUN_ON_D100=Root_ListsD100_AndD100ListsSystemFiles
set RETROIO_RUN_ON_D100=

rem The folder the tnfsd server serves, for the live TNFS tests
set TNFS_TEST_ROOT=
