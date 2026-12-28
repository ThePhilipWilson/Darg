namespace Darg.Mobile;

public interface IPhoneNetwork
{
    HttpClient Client(TimeSpan timeout, string? pinnedFingerprint = null, Action<string>? mismatch = null);
}
