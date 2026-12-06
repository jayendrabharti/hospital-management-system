using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SmartHospital.Application.Common;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Operations;

namespace SmartHospital.Application.Notifications;

public sealed record Notice(NotificationType Type, string Title, string Body, string? Link = null, string? Email = null);

/// <summary>Writes the in-app inbox and pushes a live event. Delivery problems never fail the calling operation.</summary>
public class Notifier(
    IAppDbContextFactory dbFactory,
    IRealtimeBus bus,
    IAppEmailSender email,
    IUserAccountService accounts,
    TimeProvider clock,
    ILogger<Notifier> logger)
{
    public async Task SendAsync(IEnumerable<string?> userIds, Notice notice)
    {
        var recipients = userIds.Where(id => !string.IsNullOrEmpty(id)).Select(id => id!).Distinct().ToList();
        try
        {
            if (recipients.Count > 0)
            {
                await using var db = await dbFactory.CreateAsync();
                var now = clock.GetUtcNow().UtcDateTime;
                db.Notifications.AddRange(recipients.Select(id => new Notification
                {
                    UserId = id, Type = notice.Type, Title = notice.Title, Body = notice.Body,
                    Link = notice.Link, CreatedAtUtc = now,
                }));
                await db.SaveChangesAsync();
                foreach (var id in recipients)
                    bus.Publish(Topics.User(id), new RealtimeEvent(RealtimeEventType.NotificationReceived));
            }

            if (!string.IsNullOrWhiteSpace(notice.Email))
                await email.SendAsync(notice.Email, notice.Title, notice.Body);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not deliver notification '{Title}'", notice.Title);
        }
    }

    public async Task SendToHospitalRoleAsync(int hospitalId, string role, Notice notice)
    {
        await using var db = await dbFactory.CreateAsync();
        var ids = await db.StaffMemberships.Where(m => m.HospitalId == hospitalId && m.Role == role)
            .Select(m => m.UserId).ToListAsync();
        await SendAsync(ids, notice);
    }

    public async Task SendToPlatformAdminsAsync(Notice notice) =>
        await SendAsync(await accounts.UserIdsInRoleAsync(Roles.PlatformAdmin), notice);
}

public class InboxService(IAppDbContextFactory dbFactory, AccessGuard access, IRealtimeBus bus)
{
    public async Task<(int Unread, List<Notification> Latest)> GetAsync(int take = 20)
    {
        if (await access.FindUserAsync() is not { } user) return (0, []);
        await using var db = await dbFactory.CreateAsync();
        var mine = db.Notifications.AsNoTracking().Where(n => n.UserId == user.UserId);
        return (await mine.CountAsync(n => !n.IsRead),
            await mine.OrderByDescending(n => n.CreatedAtUtc).ThenByDescending(n => n.Id).Take(take).ToListAsync());
    }

    public async Task MarkAllReadAsync()
    {
        var user = await access.RequireUserAsync();
        await using var db = await dbFactory.CreateAsync();
        await db.Notifications.Where(n => n.UserId == user.UserId && !n.IsRead)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true));
        bus.Publish(Topics.User(user.UserId), new RealtimeEvent(RealtimeEventType.NotificationReceived));
    }
}
