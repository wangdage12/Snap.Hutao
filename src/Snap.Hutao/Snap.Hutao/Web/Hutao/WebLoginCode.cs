namespace Snap.Hutao.Web.Hutao;

internal sealed class WebLoginCode
{
    public required string Code { get; init; }

    public required string Url { get; init; }

    public required int ExpiresIn { get; init; }
}
