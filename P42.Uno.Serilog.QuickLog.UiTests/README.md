# UI tests of P42.Uno.Serilog.QuickLog

An application that tests itself: it opens the library's dialogs, presses their buttons and checks the outcome, then relaunches itself to check that a `Fatal` event is reported by the next session. It takes about a minute. Do not use its window meanwhile, and run only one desktop copy at a time: they share the folder that reports are saved in.

From this folder:
```shell
dotnet run -f net11.0-desktop
dotnet run -f net11.0-browserwasm
```

Results are written to the console (in a browser: the developer console) and shown in the window. They end with a line like `DONE  25 passed, 0 failed`. On desktop the application then closes, and its exit code is the number of failed tests.

To add a test, write a method that takes a `TestContext` and add it to the `All` list of its class in `Tests`.

Not tested: the Share button, and the Copy button on desktop (it would overwrite your clipboard). There are no iOS, Android or Windows App SDK versions of this application yet.
