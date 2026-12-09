using System.Text.RegularExpressions;

namespace AgentBar;

/// Masks anything in a command line that looks like a credential before it is shown or exported.
public static partial class Secrets
{
    const string Hidden = "***";

    public static string Mask(string text)
    {
        text = Flag().Replace(text, m => m.Groups[1].Value + Hidden);
        text = Header().Replace(text, m => m.Groups[1].Value + Hidden);
        text = Prefixed().Replace(text, m => m.Groups[1].Value + Hidden);
        text = UrlPassword().Replace(text, m => m.Groups[1].Value + Hidden + "@");
        return Blob().Replace(text, Hidden);
    }

    // --api-key=x, --token x, -password:x, /secret=x
    [GeneratedRegex(@"(?i)((?:--?|/)(?:[a-z]+[-_])?(?:api[-_]?key|key|token|secret|password|passwd|pwd|auth)(?:[=:]|\s+))(""[^""]*""|'[^']*'|\S+)")]
    private static partial Regex Flag();

    // Authorization: Bearer x, Bearer x, Basic x
    [GeneratedRegex(@"(?i)(\b(?:bearer|basic)\s+)[A-Za-z0-9._~+/=\-]{8,}")]
    private static partial Regex Header();

    // sk-..., sk-or-v1-..., sk-ant-..., ghp_..., github_pat_..., xai-..., gsk_..., AIza..., glpat-...
    [GeneratedRegex(@"\b(sk-(?:or-v1-|ant-|proj-)?|gh[pousr]_|github_pat_|xai-|gsk_|AIza|glpat-|hf_|npm_)[A-Za-z0-9_\-]{8,}")]
    private static partial Regex Prefixed();

    // https://user:password@host
    [GeneratedRegex(@"(://[^/\s:@]+:)[^@\s/]+@")]
    private static partial Regex UrlPassword();

    // long opaque runs (base64 / hex / -EncodedCommand payloads); paths and words break them up
    [GeneratedRegex(@"(?<![A-Za-z0-9+/=_\-])[A-Za-z0-9+/=_\-]{40,}(?![A-Za-z0-9+/=_\-])")]
    private static partial Regex Blob();
}
