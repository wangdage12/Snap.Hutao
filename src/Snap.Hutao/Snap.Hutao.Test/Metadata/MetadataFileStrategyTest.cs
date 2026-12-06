using Snap.Hutao.Service.Metadata;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace Snap.Hutao.Test.Metadata;

[TestClass]
public sealed class MetadataFileStrategyTest
{
    [TestMethod]
    [DataRow(false, """[{"id":"123"}]""", """[{"id":"invalid"}]""")]
    [DataRow(true, """{"id":"123"}""", """{"name":"No ID"}""")]
    public async Task RejectsExistingFileWithIncompatibleMetadata(bool scattered, string valid, string invalid)
    {
        var strategy = MetadataFileStrategy.Create<MetadataItem>("Item", scattered);
        JsonSerializerOptions options = new()
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
        };
        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, valid);
            Assert.IsTrue(await strategy.ValidateFileAsync(path, options, default));

            await File.WriteAllTextAsync(path, invalid);
            await Assert.ThrowsExactlyAsync<JsonException>(async () =>
            {
                await strategy.ValidateFileAsync(path, options, default);
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    public sealed record MetadataItem
    {
        public required int Id { get; init; }
    }
}
