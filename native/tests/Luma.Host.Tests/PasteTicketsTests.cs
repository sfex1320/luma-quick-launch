using Luma.Host.Services;
using Xunit;

namespace Luma.Host.Tests;
public class PasteTicketsTests
{
    [Fact] public void SnapshotIsImmutableClientBoundAndSingleUse()
    {
        var tickets = new PasteTickets();
        var paths = new[] { @"C:\Docs\report.txt" };
        var token = tickets.Add("search", new(paths, "move", 12));
        paths[0] = @"C:\changed.txt";
        Assert.Throws<InvalidOperationException>(() => tickets.Take("dock", token));
        Assert.Equal(@"C:\Docs\report.txt", Assert.Single(tickets.Take("search", token).Paths));
        Assert.Throws<InvalidOperationException>(() => tickets.Take("search", token));
    }
    [Fact] public void RepeatedCancelledPreparationsReplaceOldTicketAndDetachRevokesIt()
    {
        var tickets = new PasteTickets();
        string previous = "";
        for (var i = 0; i < 40; i++)
        {
            var next = tickets.Add("dock", new([@"C:\Docs"], "copy", 0));
            if (previous.Length > 0) Assert.Throws<InvalidOperationException>(() => tickets.Take("dock", previous));
            previous = next;
        }
        tickets.Detach("dock");
        Assert.Throws<InvalidOperationException>(() => tickets.Take("dock", previous));
    }
    [Fact] public void ExpiredAndInvalidPathsCannotAuthorizeDiskWork()
    {
        var now = DateTimeOffset.UtcNow; var tickets = new PasteTickets(() => now);
        Assert.Throws<InvalidOperationException>(() => tickets.Add("dock", new(["https://example.com"], "copy", 0)));
        var token = tickets.Add("dock", new([@"C:\Docs"], "copy", 0));
        now = now.AddMinutes(3);
        Assert.Throws<InvalidOperationException>(() => tickets.Take("dock", token));
    }
}
