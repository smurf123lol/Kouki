using System.Diagnostics;

namespace Kouki.Tests;

/// <summary>
/// Тесты скриптов обучения RuBERT и настройки окружения на сервере (T106).
/// Проверяет наличие скриптов, их синтаксис (bash -n), обработку аргументов и ключевые контракты.
/// </summary>
public sealed class IntentTrainingToolingAssetsTests
{
    private static string Script(params string[] parts)
        => File.ReadAllText(TestPaths.Path(parts));

    private static string SetupTrainEnv() => Script("tools", "setup-train-env.sh");

    private static string TrainIntents() => Script("tools", "train-intents.sh");

    [Fact]
    public void Setup_train_env_script_exists_and_contains_uv_and_torch_commands()
    {
        string script = SetupTrainEnv();

        Assert.Contains("venv-train", script, StringComparison.Ordinal);
        Assert.Contains("uv", script, StringComparison.Ordinal);
        Assert.Contains("https://download.pytorch.org/whl/cpu", script, StringComparison.Ordinal);
        Assert.Contains("torch", script, StringComparison.Ordinal);
        Assert.Contains("transformers", script, StringComparison.Ordinal);
        Assert.Contains("onnx", script, StringComparison.Ordinal);
        Assert.Contains("onnxruntime", script, StringComparison.Ordinal);
        Assert.Contains("scikit-learn", script, StringComparison.Ordinal);
        Assert.Contains("numpy", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Train_intents_script_exists_and_implements_pipeline_steps()
    {
        string script = TrainIntents();

        Assert.Contains("Kouki.IntentDataset", script, StringComparison.Ordinal);
        Assert.Contains("train_intent_bert.py", script, StringComparison.Ordinal);
        Assert.Contains("rubert-tiny2-intents.onnx", script, StringComparison.Ordinal);
        Assert.Contains("intents.json", script, StringComparison.Ordinal);
        Assert.Contains("vocab.txt", script, StringComparison.Ordinal);
        Assert.Contains("--check", script, StringComparison.Ordinal);
        Assert.Contains("--deploy", script, StringComparison.Ordinal);
        Assert.Contains("kouki.service", script, StringComparison.Ordinal);
        Assert.Contains("/api/health", script, StringComparison.Ordinal);
        Assert.Contains("/api/classify", script, StringComparison.Ordinal);
        Assert.Contains("rubert-tiny2-onnx", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Scripts_pass_bash_n_syntax_check()
    {
        string? bash = FindBash();
        if (bash is null)
        {
            return;
        }

        string setupScript = TestPaths.Path("tools", "setup-train-env.sh");
        string trainScript = TestPaths.Path("tools", "train-intents.sh");

        Assert.Equal(0, RunBash(bash, "-n", setupScript).ExitCode);
        Assert.Equal(0, RunBash(bash, "-n", trainScript).ExitCode);
    }

    [Fact]
    public void Setup_train_env_help_prints_usage()
    {
        string? bash = FindBash();
        if (bash is null)
        {
            return;
        }

        string script = TestPaths.Path("tools", "setup-train-env.sh");
        var result = RunBash(bash, script, "--help");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Использование:", result.Output, StringComparison.Ordinal);
        Assert.Contains("--venv-dir", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Train_intents_help_prints_usage()
    {
        string? bash = FindBash();
        if (bash is null)
        {
            return;
        }

        string script = TestPaths.Path("tools", "train-intents.sh");
        var result = RunBash(bash, script, "--help");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Использование:", result.Output, StringComparison.Ordinal);
        Assert.Contains("--epochs", result.Output, StringComparison.Ordinal);
        Assert.Contains("--deploy", result.Output, StringComparison.Ordinal);
        Assert.Contains("--check", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Train_intents_rejects_unknown_argument_with_exit_code_2()
    {
        string? bash = FindBash();
        if (bash is null)
        {
            return;
        }

        string script = TestPaths.Path("tools", "train-intents.sh");
        var result = RunBash(bash, script, "--definitely-invalid-option");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Неизвестный параметр:", result.Error, StringComparison.Ordinal);
    }

    private static (int ExitCode, string Output, string Error) RunBash(string bash, params string[] args)
    {
        var start = new ProcessStartInfo(bash)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("--noprofile");
        start.ArgumentList.Add("--norc");
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(30_000))
        {
            throw new TimeoutException("bash не завершился за 30 с");
        }

        return (process.ExitCode, output, error);
    }

    private static string? FindBash()
    {
        foreach (string candidate in new[]
                 {
                     "/usr/bin/bash", "/bin/bash",
                     @"C:\Program Files\Git\bin\bash.exe",
                     @"C:\Program Files\Git\usr\bin\bash.exe",
                 })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
