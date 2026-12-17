using Android.Content;
using Android.Gms.Extensions;
using Xamarin.Google.MLKit.Vision.Barcode.Common;
using Xamarin.Google.MLKit.Vision.CodeScanner;

namespace Darg.Android;

static class Scanner
{
    public static async Task<string?> Scan(Context context)
    {
        var options = new GmsBarcodeScannerOptions.Builder()
            .SetBarcodeFormats(Barcode.FormatQrCode)
            .Build();
        var client = GmsBarcodeScanning.GetClient(context, options);
        try
        {
            var barcode = (Barcode?)await client.StartScan();
            return barcode?.RawValue;
        }
        catch (Exception e) when (e.Message.Contains("cancel", StringComparison.OrdinalIgnoreCase) || e is OperationCanceledException)
        {
            return null;
        }
    }
}
