internal readonly record struct LogicTestCase(int Order, string Name, Func<bool> Assertion);

internal sealed class TestContext
{
    private readonly List<string> failures = [];

    public void Run(LogicTestCase test)
    {
        try
        {
            if (!test.Assertion())
            {
                failures.Add($"FAILED: {test.Name}");
            }
        }
        catch (Exception ex)
        {
            failures.Add($"ERROR: {test.Name}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public int Complete(int count)
    {
        if (failures.Count > 0)
        {
            foreach (var failure in failures)
            {
                Console.Error.WriteLine(failure);
            }

            return 1;
        }

        Console.WriteLine($"{count} logic tests passed.");
        return 0;
    }
}

internal static partial class TestRunner
{
    private static string FindRepositoryRoot()
{
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory != null)
    {
        if (File.Exists(Path.Combine(directory.FullName, "projects", "XIV-Mini-Util", "XivMiniUtil.csproj")))
        {
            return directory.FullName;
        }

        directory = directory.Parent;
    }

    return Directory.GetCurrentDirectory();
}

    private static string ExtractMethodBody(string source, string signature)
{
    var signatureIndex = source.IndexOf(signature, StringComparison.Ordinal);
    if (signatureIndex < 0)
    {
        return string.Empty;
    }

    var bodyStart = source.IndexOf('{', signatureIndex);
    if (bodyStart < 0)
    {
        return string.Empty;
    }

    var depth = 0;
    for (var index = bodyStart; index < source.Length; index++)
    {
        if (source[index] == '{')
        {
            depth++;
        }
        else if (source[index] == '}')
        {
            depth--;
            if (depth == 0)
            {
                return source.Substring(bodyStart, index - bodyStart + 1);
            }
        }
    }

    return source[bodyStart..];
}

    private static int CountOccurrences(string text, string value)
{
    var count = 0;
    var index = 0;
    while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
    {
        count++;
        index += value.Length;
    }

    return count;
}

}
