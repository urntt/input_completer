namespace InputCompleter.Benchmarks;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            return await BenchmarkApplication.RunAsync(args, CancellationToken.None).ConfigureAwait(false);
        }
        catch (BenchmarkInputException exception)
        {
            Console.Error.WriteLine($"输入错误：{exception.Message}");
            return 3;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("评测已取消。");
            return 4;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"评测失败：{exception.GetType().Name}: {exception.Message}");
            return 5;
        }
    }
}
