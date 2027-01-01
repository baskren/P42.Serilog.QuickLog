using System;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;

namespace P42.Uno.Serilog.QuickLog.Internal;

/// <summary>
/// Call on the UI thread
/// </summary>
internal static class ReportSharing
{
    public static bool IsShareSupported
    {
        get
        {
            try
            {
                return DataTransferManager.IsSupported();
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public static void Copy(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
#if WINDOWS
            Clipboard.Flush();      // keep it on the clipboard after the application closes
#endif
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    public static void Share(Window window, string title, string text)
    {
        try
        {
#if WINDOWS
            // WinUI 3: there is no "current view", the share UI must be given the window
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            var manager = DataTransferManagerInterop.GetForWindow(handle);
#else
            var manager = DataTransferManager.GetForCurrentView();
#endif
            manager.DataRequested += OnDataRequested;
#if WINDOWS
            DataTransferManagerInterop.ShowShareUIForWindow(handle);
#else
            DataTransferManager.ShowShareUI();
#endif
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            Copy(text);     // do not lose the report
        }
        return;

        void OnDataRequested(DataTransferManager sender, DataRequestedEventArgs args)
        {
            sender.DataRequested -= OnDataRequested;
            args.Request.Data.Properties.Title = title;
            args.Request.Data.SetText(text);
        }
    }
}
