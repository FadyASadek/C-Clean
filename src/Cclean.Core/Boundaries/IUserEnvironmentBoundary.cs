namespace Cclean.Boundaries;

public interface IUserEnvironmentBoundary
{
    string? GetUserEnvironmentVariable(string variableName);

    void SetUserEnvironmentVariable(string variableName, string value);
}
