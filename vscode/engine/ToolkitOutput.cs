namespace CradleToolkit;

internal static class ToolkitOutput
{
    internal static void Info(string message) => Console.Error.WriteLine(message);
    internal static void Warning(string message) => Console.Error.WriteLine(message);
}
