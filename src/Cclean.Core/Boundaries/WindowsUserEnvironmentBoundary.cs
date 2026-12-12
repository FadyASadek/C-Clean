namespace Cclean.Boundaries;

public sealed class WindowsUserEnvironmentBoundary : IUserEnvironmentBoundary
{
    public string? GetUserEnvironmentVariable(string variableName)
    {
        string validatedName = ValidateVariableName(variableName);
        return Environment.GetEnvironmentVariable(validatedName, EnvironmentVariableTarget.User);
    }

    public void SetUserEnvironmentVariable(string variableName, string value)
    {
        string validatedName = ValidateVariableName(variableName);
        ArgumentNullException.ThrowIfNull(value);
        Environment.SetEnvironmentVariable(validatedName, value, EnvironmentVariableTarget.User);
    }

    private static string ValidateVariableName(string variableName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(variableName);
        if (variableName.Contains('\0'))
        {
            throw new ArgumentException(
                "Environment variable name cannot contain null characters.",
                nameof(variableName));
        }

        return variableName.Trim();
    }
}
