internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        using var window = new ConnectionForm();
        var originalOut = Console.Out;
        var originalError = Console.Error;
        Console.SetOut(window.CreateLogWriter(originalOut));
        Console.SetError(window.CreateLogWriter(originalError));
        try
        {
            Application.Run(window);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }
}
