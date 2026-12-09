using System.Collections.Concurrent;
using Keen.Game2.Client.UI.InGame;
using Keen.Game2.Client.UI.Shared.SystemNotification;
using Keen.VRage.Core.Game.Systems;

namespace SE2TARIAN.Game;

internal static class CompletionNotifications
{
    private sealed record Notice(Session World, string Key, string Title, string Detail);
    private static readonly ConcurrentQueue<Notice> Pending = new();

    internal static void Add(Session world, string key, string title, string detail) =>
        Pending.Enqueue(new Notice(world, key, title, detail));

    internal static void Show(Session? client, Session? world, string? key)
    {
        while (Pending.TryPeek(out var notice))
        {
            if (!ReferenceEquals(notice.World, world) || notice.Key != key)
            {
                Pending.TryDequeue(out _);
                continue;
            }
            var ui = client?.SessionComponents.Components.OfType<SessionInGameUISessionComponent>().FirstOrDefault();
            if (ui?.DisplayNotification(new NotificationViewModel(notice.Title, notice.Detail, TimeSpan.FromSeconds(8))) is null)
                return;
            Pending.TryDequeue(out _);
            return;
        }
    }
}
