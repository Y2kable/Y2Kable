namespace Y2Kable;
internal sealed record PairingCode(bool Valid, string? Digits, string Reason, string Message)
{
    public static PairingCode Parse(string raw)
    {
        if (raw.Length > 64) return new(false, null, "too_long", "Too much text. Replace it with only the six-digit pairing code.");
        var digits = new string(raw.Where(c => !char.IsWhiteSpace(c) && c != '-' && c is not (>= '\u2010' and <= '\u2014')).ToArray());
        if (digits.Any(c => !char.IsAsciiDigit(c))) return new(false, null, "invalid_character", "Use digits 0–9 only. Spaces and hyphens are allowed; labels and other characters are not.");
        if (digits.Length > 6) return new(false, null, "extra_digits", "There are more than six digits. Replace this with the temporary code from the portal.");
        if (digits.Length < 6) return new(false, null, "incomplete", $"{digits.Length} of 6 digits entered. Type or paste the temporary code, including any starting zero.");
        return new(true, digits, "ready", "Six digits entered. Choose Pair and watch.");
    }
}
public sealed class PairingFailure(string phase, string message, bool credentialSaved = false, Exception? inner = null) : Exception(message, inner)
{
    public string Phase { get; } = phase;
    public bool CredentialSaved { get; } = credentialSaved;
}
public sealed class ClientRequestFailure(string code,string message,System.Net.HttpStatusCode status):System.Net.Http.HttpRequestException(message,null,status)
{
    public string Code{get;}=code;
}
