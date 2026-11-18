namespace Kouki.Tests.PluginHost.Fixtures.LifecyclePair;

/// <summary>Пишет строки жизненного цикла в файл из KOUKI_TEST_LIFECYCLE_LOG.</summary>
internal static class LifecycleLog
{
    public const string EnvironmentVariable = "KOUKI_TEST_LIFECYCLE_LOG";

    public static void Write(string line)
    {
        string? path = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                File.AppendAllText(path, line + Environment.NewLine);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(10);
            }
        }
    }
}
