using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace P42.Serilog.QuickLog;

#pragma warning disable CA1068
public sealed class ProgressLogger(
#pragma warning restore CA1068
    string title,
    double startValue,
    Func<double, bool> valueCompletionTest,
    string messageTemplate,
    object?[]? messageParameters = null,
    Dictionary<string, object?>? attachedProperties = null,
    CancellationToken token = default,
    string callerClass = "",
    [CallerMemberName] string callerMethod = "",
    [CallerLineNumber] int lineNumber = 0)
    : BaseValueStateLogger<double>(LogLevel.Progress, title, startValue, messageTemplate, messageParameters,
        attachedProperties, token, callerClass, callerMethod, lineNumber)
{

    #region Properties

    /// <summary>
    /// Given a new value, returns true if that value completes the logger (e.g. <c>v => v >= 1.0</c>).
    /// </summary>
    /// <remarks>
    /// Called before the value is stored: decide from the argument, not from Value.  Not called while the
    /// logger's lock is held, so reading Value or Status from it does not deadlock.
    /// </remarks>
    // Set by an initializer (not the constructor body), so it is ready if the logger is reached from the base
    // constructor (e.g. by a QLog.Logged subscriber that sets Value).
    // ReSharper disable once MemberCanBePrivate.Global
    public Func<double, bool> ValueCompletionTest { get; } =
        valueCompletionTest ?? throw new ArgumentNullException(nameof(valueCompletionTest));

    #endregion


    #region Methods

    protected override bool IsValueCompletedTest(double value)
        => ValueCompletionTest.Invoke(value);

    #endregion

}
