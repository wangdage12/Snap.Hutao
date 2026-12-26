using Snap.Hutao.Service.Game.FileSystem;
using System;
using System.IO;
using System.Threading;

namespace Snap.Hutao.Test
{
    [TestClass]
    public sealed class VideoMigrationTest
    {
        [TestMethod]
        [DataRow("restore")]
        [DataRow("relative")]
        [DataRow("cancel")]
        [DataRow("missing")]
        [DataRow("changed")]
        [DataRow("retarget")]
        public void HandlesExistingJunction(string scenario)
        {
            if (!OperatingSystem.IsWindows())
            {
                Assert.Inconclusive("Requires Windows.");
            }

            DirectoryInfo root = Directory.CreateTempSubdirectory();
            DirectoryInfo data = root.CreateSubdirectory("YuanShen_Data");
            DirectoryInfo streaming = data.CreateSubdirectory("StreamingAssets");
            string link = VideoAssetsMigration.GetGameVideoDirectory(data.FullName);
            string target = root.CreateSubdirectory("原有动画").FullName;
            string video = Path.Combine(target, "intro.usm");
            string other = root.CreateSubdirectory("other").FullName;
            try
            {
                Assert.AreEqual(Path.Combine(streaming.FullName, "VideoAssets"), link);
                Assert.IsNull(VideoAssetsMigration.GetLinkTarget(link));
                Assert.IsNull(VideoAssetsMigration.GetLinkTarget(target));
                if (scenario == "relative")
                {
                    try
                    {
                        Directory.CreateSymbolicLink(link, Path.GetRelativePath(streaming.FullName, target));
                    }
                    catch (IOException ex) when ((ex.HResult & 0xFFFF) == 1314)
                    {
                        Assert.Inconclusive("Creating symbolic links requires Developer Mode or symlink privileges.");
                    }
                }
                else
                {
                    VideoAssetsMigration.CreateJunction(link, target);
                }

                Assert.AreEqual(target, VideoAssetsMigration.GetLinkTarget(link));
                if (scenario == "missing")
                {
                    Directory.Delete(target);
                    Assert.AreEqual(target, VideoAssetsMigration.GetLinkTarget(link));
                    Assert.Throws<IOException>(() => VideoAssetsMigration.Restore(link, target, _ => { }, default));
                    Assert.AreEqual(target, VideoAssetsMigration.GetLinkTarget(link));
                    return;
                }

                File.WriteAllText(video, "intro");
                switch (scenario)
                {
                    case "relative":
                    case "restore":
                        Assert.IsNull(VideoAssetsMigration.Restore(link, target, _ => { }, default));
                        Assert.IsNull(VideoAssetsMigration.GetLinkTarget(link));
                        string restored = Path.Combine(link, "intro.usm");
                        Assert.AreEqual("intro", File.ReadAllText(restored));
                        File.WriteAllText(restored, "changed");
                        break;
                    case "cancel":
                        using (CancellationTokenSource cancellation = new())
                        {
                            Assert.Throws<OperationCanceledException>(() => VideoAssetsMigration.Restore(link, target, _ => cancellation.Cancel(), cancellation.Token));
                        }

                        Assert.AreEqual(target, VideoAssetsMigration.GetLinkTarget(link));
                        break;
                    case "changed":
                        Assert.Throws<IOException>(() => VideoAssetsMigration.Restore(link, target,
                            _ => File.WriteAllText(Path.Combine(target, "added.usm"), "added"), default));
                        Assert.AreEqual(target, VideoAssetsMigration.GetLinkTarget(link));
                        break;
                    case "retarget":
                        Assert.Throws<IOException>(() => VideoAssetsMigration.Restore(link, target, _ =>
                        {
                            Directory.Delete(link);
                            VideoAssetsMigration.CreateJunction(link, other);
                        }, default));
                        Assert.AreEqual(other, VideoAssetsMigration.GetLinkTarget(link));
                        break;
                }

                Assert.AreEqual("intro", File.ReadAllText(video));
                Assert.IsEmpty(Directory.GetDirectories(streaming.FullName, "VideoAssets.*", new EnumerationOptions { MatchType = MatchType.Simple }));
            }
            finally
            {
                if (new DirectoryInfo(link).LinkTarget is not null)
                {
                    Directory.Delete(link);
                }

                root.Delete(true);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void MovesAcrossVolumesOrRollsBackIfSourceChanges(bool changeSource)
        {
            if (!OperatingSystem.IsWindows() || Path.GetPathRoot(AppContext.BaseDirectory) == Path.GetPathRoot(Path.GetTempPath()))
            {
                Assert.Inconclusive("Requires Windows with test output and temp on different volumes.");
            }

            DirectoryInfo origin = Directory.CreateTempSubdirectory();
            DirectoryInfo target = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N")));
            string source = VideoAssetsMigration.GetGameVideoDirectory(Path.Combine(origin.FullName, "YuanShen_Data"));
            try
            {
                string destination = Path.Combine(target.FullName, "VideoAssets");
                Directory.CreateDirectory(Path.Combine(source, "sub"));
                const string FileName = "sub/测试.usm";
                File.WriteAllText(Path.Combine(source, FileName), "cutscene");
                if (changeSource)
                {
                    Assert.ThrowsExactly<IOException>(() => VideoAssetsMigration.Move(source, destination,
                        _ => File.WriteAllText(Path.Combine(source, "other"), "new"), default));
                    Assert.IsNull(Directory.ResolveLinkTarget(source, false));
                    Assert.IsFalse(Directory.Exists(destination));
                    Assert.IsTrue(File.Exists(Path.Combine(source, "other")));
                }
                else
                {
                    Assert.IsNull(VideoAssetsMigration.Move(source, destination, _ => { }, default));
                    Assert.AreEqual(destination, Directory.ResolveLinkTarget(source, true)!.FullName);
                    Assert.AreEqual("cutscene", File.ReadAllText(Path.Combine(destination, FileName)));
                    Assert.ThrowsExactly<IOException>(() => VideoAssetsMigration.Move(source, destination, _ => { }, default));
                    Assert.AreEqual(destination, VideoAssetsMigration.GetLinkTarget(source));
                    Assert.IsNull(VideoAssetsMigration.Restore(source, destination, _ => { }, default));
                    Assert.IsNull(VideoAssetsMigration.GetLinkTarget(source));
                    Assert.AreEqual("cutscene", File.ReadAllText(Path.Combine(destination, FileName)));
                }

                Assert.AreEqual("cutscene", File.ReadAllText(Path.Combine(source, FileName)));
            }
            finally
            {
                if (Directory.Exists(source) && Directory.ResolveLinkTarget(source, false) is not null)
                {
                    Directory.Delete(source);
                }

                origin.Delete(true);
                target.Delete(true);
            }
        }
    }
}

namespace Snap.Hutao.Service.Game.FileSystem
{
    // The standalone tests link the migration code without the WinUI resource generator.
    internal static class SH
    {
        public const string VideoMigrationChanged = "Source changed";
        public const string VideoMigrationSpace = "Insufficient space";
    }
}
