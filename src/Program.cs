internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        using var window = new ConnectionForm();
        var originalOut = Console.Out;
        var originalError = Console.Error;

        StreamWriter? fileLog = null;
        string? logPath = null;
        string? logInitializationError = null;
        try
        {
            string logDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RacerSBridge", "Logs");
            Directory.CreateDirectory(logDirectory);
            logPath = Path.Combine(logDirectory,
                $"RacerSBridge-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}.log");
            fileLog = new StreamWriter(logPath, append: false, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
        }
        catch (Exception error)
        {
            logInitializationError = $"Impossible de créer le fichier de journal : {error.Message}";
        }

        Console.SetOut(window.CreateLogWriter(originalOut, fileLog));
        Console.SetError(window.CreateLogWriter(originalError, fileLog));
        try
        {
            if (logPath is not null)
                Console.WriteLine($"Journal complet : {logPath}");
            else if (logInitializationError is not null)
                Console.Error.WriteLine(logInitializationError);
            Application.Run(window);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            fileLog?.Dispose();
        }
    }
}
