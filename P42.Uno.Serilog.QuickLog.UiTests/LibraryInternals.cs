using System;
using System.Collections.Generic;
using System.Reflection;
using P42.Uno.Serilog.QuickLog;

namespace QuickLogUiTests;

/// <summary>
/// The only access to the library's internals.  If one is renamed, the tests that use it fail with the missing name.
/// </summary>
internal static class LibraryInternals
{
    private const BindingFlags All = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;

    private static Type Type(string name)
        => typeof(QLogUno).Assembly.GetType("P42.Uno.Serilog.QuickLog.Internal." + name)
           ?? throw new MissingMemberException(name);

    private static object? Invoke(string type, string method, params object?[] parameters)
        => (Type(type).GetMethod(method, All) ?? throw new MissingMethodException(type, method)).Invoke(null, parameters);

    private static object Presenter
        => (typeof(QLogUno).GetField("_presenter", All) ?? throw new MissingFieldException(nameof(QLogUno), "_presenter"))
            .GetValue(null) ?? throw new InvalidOperationException("QLogUno.Init was not called");

    private static T PresenterField<T>(string name)
        => (T)(Presenter.GetType().GetField(name, All) ?? throw new MissingFieldException("DialogPresenter", name))
            .GetValue(Presenter)!;

    /// <summary>Reports waiting to be sent, logged in this session</summary>
    public static List<string> CurrentReports => PresenterField<List<string>>("_currentReports");

    /// <summary>The document that Copy and Share would send now</summary>
    public static string BuildDocument(QLogUnoOptions options)
        => (string)Invoke("CrashReportBuilder", "BuildDocument",
            PresenterField<List<string>>("_previousReports"), CurrentReports, 0, options,
            PresenterField<object>("_application"))!;

    /// <summary>Reports saved for the next session</summary>
    public static List<string> StoredReports
    {
        get => (List<string>)Invoke("CrashReportStore", "Load")!;
        set => Invoke("CrashReportStore", "Save", value);
    }
}
