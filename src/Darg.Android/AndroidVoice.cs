using Android.App;
using Android.Content;
using Android.Speech;
using Darg.Mobile;

namespace Darg.Android;

sealed class AndroidVoice(Activity activity) : IVoiceInput
{
    public const int RequestCode = 7007;

    TaskCompletionSource<string?>? _pending;

    static Intent Recognise()
    {
        var intent = new Intent(RecognizerIntent.ActionRecognizeSpeech);
        intent.PutExtra(RecognizerIntent.ExtraLanguageModel, RecognizerIntent.LanguageModelFreeForm);
        intent.PutExtra(RecognizerIntent.ExtraPrompt, "Say it to Fettle");
        intent.PutExtra(RecognizerIntent.ExtraMaxResults, 1);
        return intent;
    }

    public bool Available => activity.PackageManager?.QueryIntentActivities(Recognise(), 0)?.Count > 0;

    public Task<string?> Listen()
    {
        _pending?.TrySetResult(null);
        var pending = new TaskCompletionSource<string?>();
        _pending = pending;
        try { activity.StartActivityForResult(Recognise(), RequestCode); }
        catch (ActivityNotFoundException) { pending.TrySetResult(null); }
        return pending.Task;
    }

    public void Result(Result code, Intent? data)
    {
        var said = code == global::Android.App.Result.Ok ? data?.GetStringArrayListExtra(RecognizerIntent.ExtraResults)?.FirstOrDefault() : null;
        _pending?.TrySetResult(said);
        _pending = null;
    }
}
