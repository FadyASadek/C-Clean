namespace Cclean.Boundaries;

public sealed record NotificationMessage(string Title, string Body, bool IsWarning = true);

public interface INotificationBoundary
{
    bool TryShowNotification(NotificationMessage message);
}

public sealed class PassiveNotificationBoundary : INotificationBoundary
{
    public bool TryShowNotification(NotificationMessage message) => false;
}
