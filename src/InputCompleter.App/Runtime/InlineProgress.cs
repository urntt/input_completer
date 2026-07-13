namespace InputCompleter.App.Runtime;

internal sealed class InlineProgress<T>(Action<T> callback) : IProgress<T>
{
    private readonly Action<T> callback = callback ?? throw new ArgumentNullException(nameof(callback));

    public void Report(T value) => callback(value);
}
