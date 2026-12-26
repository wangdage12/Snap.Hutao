using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Snap.Hutao.Service.Game.FileSystem;

internal static partial class VideoAssetsMigration
{
    public const string DirectoryName = "VideoAssets";

    public static string GetGameVideoDirectory(string dataDirectory)
    {
        return Path.Combine(dataDirectory, "StreamingAssets", DirectoryName);
    }

    public static string? Move(string source, string destination, Action<double> progress, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(source) || !Path.IsPathFullyQualified(destination))
        {
            throw new IOException(destination);
        }

        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        if (Path.GetFileName(source) != DirectoryName || Path.GetFileName(destination) != DirectoryName
            || string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase)
            || new DriveInfo(Path.GetPathRoot(destination)!).DriveType != DriveType.Fixed || Path.Exists(destination))
        {
            throw new IOException(destination);
        }

        // Reject junctions in the parent path too, so the copy cannot point back into the source.
        EnsureLocalPath(new DirectoryInfo(source));
        EnsureLocalPath(new DirectoryInfo(destination).Parent!);
        string id = Guid.NewGuid().ToString("N");
        string staging = $"{destination}.{id}.partial";
        string link = $"{source}.{id}.link";
        string backup = $"{source}.{id}.original";
        Directory.CreateDirectory(staging);
        try
        {
            Dictionary<string, Entry> entries = CopyVerified(source, staging, progress, token);
            Directory.Move(staging, destination);
            try
            {
                CreateJunction(link, destination);
                if (!string.Equals(Directory.ResolveLinkTarget(link, true)?.FullName, destination, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException(link);
                }

                token.ThrowIfCancellationRequested();
                Directory.Move(source, backup);
                try
                {
                    VerifyUnchanged(backup, entries);
                    Directory.Move(link, source);
                }
                catch
                {
                    Directory.Move(backup, source);
                    throw;
                }
            }
            catch
            {
                // Never remove the verified copy if rollback itself failed.
                if (Directory.Exists(source) && !Directory.Exists(backup))
                {
                    Directory.Move(destination, staging);
                }

                throw;
            }
        }
        finally
        {
            if (Directory.Exists(link))
            {
                Directory.Delete(link);
            }

            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, true);
            }
        }

        try
        {
            Directory.Delete(backup, true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return backup;
        }
    }

    public static string? GetLinkTarget(string path)
    {
        DirectoryInfo directory = new(path);
        if (directory.LinkTarget is null)
        {
            return null;
        }

        return directory.ResolveLinkTarget(false)?.FullName;
    }

    public static string? Restore(string link, string expectedTarget, Action<double> progress, CancellationToken token)
    {
        link = Path.GetFullPath(link);
        if (Path.GetFileName(link) != DirectoryName || string.IsNullOrEmpty(expectedTarget)
            || !string.Equals(GetLinkTarget(link), expectedTarget, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(SH.VideoMigrationChanged);
        }

        EnsureLocalPath(new DirectoryInfo(link).Parent);
        string source = Directory.ResolveLinkTarget(link, true)?.FullName ?? throw new IOException(link);
        DirectoryInfo directory = new(source);
        if (directory.Parent is null || link.StartsWith(Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(source);
        }

        EnsureLocalPath(directory);
        string id = Guid.NewGuid().ToString("N");
        string staging = $"{link}.{id}.partial";
        string backup = $"{link}.{id}.link";
        Directory.CreateDirectory(staging);
        try
        {
            Dictionary<string, Entry> entries = CopyVerified(source, staging, progress, token);
            VerifyUnchanged(source, entries);
            token.ThrowIfCancellationRequested();
            Directory.Move(link, backup);
            try
            {
                // A relative link still resolves from the same parent after the rename.
                if (!string.Equals(GetLinkTarget(backup), expectedTarget, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(Directory.ResolveLinkTarget(backup, true)?.FullName, source, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException(SH.VideoMigrationChanged);
                }

                Directory.Move(staging, link);
            }
            catch
            {
                Directory.Move(backup, link);
                throw;
            }
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, true);
            }
        }

        try
        {
            // Existing links may reference a shared folder. Remove only the link itself.
            Directory.Delete(backup);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return backup;
        }
    }

    private static Dictionary<string, Entry> CopyVerified(string source, string staging, Action<double> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Dictionary<string, Entry> entries = Snapshot(source);
        long total = entries.Values.Sum(entry => entry.Length);
        if (new DriveInfo(Path.GetPathRoot(staging)!).AvailableFreeSpace < total)
        {
            throw new IOException(SH.VideoMigrationSpace);
        }

        long copied = 0;
        byte[] buffer = new byte[1024 * 1024];
        foreach ((string relative, Entry entry) in entries)
        {
            token.ThrowIfCancellationRequested();
            string target = Path.Combine(staging, relative);
            if (entry.Directory)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            using FileStream input = File.OpenRead(Path.Combine(source, relative));
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (FileStream output = new(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                int read;
                while ((read = input.Read(buffer)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                    hash.AppendData(buffer, 0, read);
                    copied += read;
                    progress(100D * copied / Math.Max(total, 1));
                }
            }

            using (FileStream check = File.OpenRead(target))
            {
                if (check.Length != entry.Length || !SHA256.HashData(check).AsSpan().SequenceEqual(hash.GetHashAndReset()))
                {
                    throw new IOException(target);
                }
            }

            File.SetLastWriteTimeUtc(target, entry.Modified);
        }

        token.ThrowIfCancellationRequested();
        return entries;
    }

    private static void VerifyUnchanged(string source, Dictionary<string, Entry> entries)
    {
        Dictionary<string, Entry> current = Snapshot(source);
        if (current.Count != entries.Count || entries.Any(pair => !current.TryGetValue(pair.Key, out Entry value) || value != pair.Value))
        {
            throw new IOException(SH.VideoMigrationChanged);
        }
    }

    private static void EnsureLocalPath(DirectoryInfo? directory)
    {
        while (directory is not null)
        {
            if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException(directory.FullName);
            }

            directory = directory.Parent;
        }
    }

    private readonly record struct Entry(bool Directory, long Length, DateTime Modified);

    private static Dictionary<string, Entry> Snapshot(string root)
    {
        Dictionary<string, Entry> result = [];
        Visit(new DirectoryInfo(root));
        return result;

        void Visit(DirectoryInfo folder)
        {
            foreach (FileSystemInfo entry in folder.EnumerateFileSystemInfos())
            {
                entry.Refresh();
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new IOException(entry.FullName);
                }

                // Directory timestamps can change on rename. Compare names and file metadata instead.
                result.Add(Path.GetRelativePath(root, entry.FullName),
                    entry is FileInfo file ? new Entry(false, file.Length, file.LastWriteTimeUtc) : new Entry(true, 0, default));
                if (entry is DirectoryInfo child)
                {
                    Visit(child);
                }
            }
        }
    }

    internal static void CreateJunction(string path, string destination)
    {
        // A local mount-point reparse buffer works without developer mode or symlink privileges.
        byte[] substitute = Encoding.Unicode.GetBytes(@"\??\" + destination);
        byte[] display = Encoding.Unicode.GetBytes(destination);
        using MemoryStream data = new();
        using BinaryWriter writer = new(data);
        writer.Write(0xA0000003U); // IO_REPARSE_TAG_MOUNT_POINT
        writer.Write(checked((ushort)(12 + substitute.Length + display.Length)));
        writer.Write(0U); // Reserved, SubstituteNameOffset
        writer.Write((ushort)substitute.Length);
        writer.Write((ushort)(substitute.Length + 2));
        writer.Write((ushort)display.Length);
        writer.Write(substitute);
        writer.Write((ushort)0);
        writer.Write(display);
        writer.Write((ushort)0);

        Directory.CreateDirectory(path);
        const uint OpenReparsePoint = 0x00200000;
        const uint BackupSemantics = 0x02000000;
        const uint GenericWrite = 0x40000000;
        using SafeFileHandle handle = CreateFileW(path, GenericWrite, FileShare.None, 0, FileMode.Open, OpenReparsePoint | BackupSemantics, 0);
        if (handle.IsInvalid || !DeviceIoControl(handle, 0x000900A4, data.ToArray(), (int)data.Length, 0, 0, out _, 0))
        {
            throw new IOException(path, new Win32Exception(Marshal.GetLastPInvokeError()));
        }
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security, FileMode mode, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int size, nint output, int capacity, out int written, nint overlapped);
}
