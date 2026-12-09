namespace TradingStudio.Agents.Abstractions;

public class AgentException : Exception
{
    public AgentException(string message)
        : base(message)
    {
    }

    public AgentException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class AgentNotFoundException : AgentException
{
    public AgentNotFoundException(string agentName)
        : base($"Agent '{agentName}' was not found.")
    {
    }
}

public sealed class AgentBudgetExceededException : AgentException
{
    public AgentBudgetExceededException(string message)
        : base(message)
    {
    }
}

public sealed class AgentModelException : AgentException
{
    public AgentModelException(string message)
        : base(message)
    {
    }

    public AgentModelException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class AgentModelNotConfiguredException : AgentException
{
    public AgentModelNotConfiguredException(string message)
        : base(message)
    {
    }
}
