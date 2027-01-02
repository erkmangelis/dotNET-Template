using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace MyProject.Server.UnitTests;

public sealed class RoomTicketsTests
{
    private static readonly string _key = Convert.ToBase64String(Enumerable.Range(1, 32).Select(value => (byte)value).ToArray());
    private readonly FakeTimeProvider _time = new();

    [Fact]
    public void A_ticket_gives_its_role_in_its_own_room_only()
    {
        var tickets = Tickets(_key);
        var ticket = tickets.Issue("quiz-1", "host", TimeSpan.FromMinutes(5));

        Assert.Equal("host", tickets.Read(ticket, "quiz-1", userId: null)?.Role);
        Assert.Null(tickets.Read(ticket, "quiz-2", userId: null));
    }

    [Fact]
    public void A_ticket_expires()
    {
        var tickets = Tickets(_key);
        var ticket = tickets.Issue("quiz-1", "host", TimeSpan.FromMinutes(5));

        _time.Advance(TimeSpan.FromMinutes(5));

        Assert.Null(tickets.Read(ticket, "quiz-1", userId: null));
    }

    [Fact]
    public void A_ticket_for_a_user_works_for_that_user_alone()
    {
        var tickets = Tickets(_key);
        var ticket = tickets.Issue("quiz-1", "host", TimeSpan.FromMinutes(5), userId: "ana");

        Assert.Equal("host", tickets.Read(ticket, "quiz-1", "ana")?.Role);
        Assert.Null(tickets.Read(ticket, "quiz-1", "ben"));
        Assert.Null(tickets.Read(ticket, "quiz-1", userId: null));
    }

    [Fact]
    public void A_changed_forged_or_foreign_ticket_is_refused()
    {
        var tickets = Tickets(_key);
        var ticket = tickets.Issue("quiz-1", "player", TimeSpan.FromMinutes(5));
        var other = Tickets(Convert.ToBase64String(new byte[32]));
        var payload = Convert.ToBase64String("""{"room":"quiz-1","role":"host","expiresAt":99999999999}"""u8.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        Assert.Null(tickets.Read($"{payload}.{ticket.Split('.')[1]}", "quiz-1", userId: null));
        Assert.Null(other.Read(ticket, "quiz-1", userId: null));
        Assert.Null(tickets.Read("not.a-ticket", "quiz-1", userId: null));
        Assert.Null(tickets.Read(new string('a', RoomTickets.MaxLength + 1), "quiz-1", userId: null));
    }

    [Fact]
    public void Without_a_key_no_ticket_is_read()
    {
        var ticket = Tickets(_key).Issue("quiz-1", "host", TimeSpan.FromMinutes(5));

        Assert.Null(Tickets(string.Empty).Read(ticket, "quiz-1", userId: null));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("c2hvcnQ=", false)]
    [InlineData("not base64!", false)]
    public void The_key_is_empty_or_32_bytes_or_more(string key, bool valid)
    {
        Assert.Equal(valid, RoomTicketOptions.AreValid(new RoomTicketOptions { Key = key }));
        Assert.True(RoomTicketOptions.AreValid(new RoomTicketOptions { Key = _key }));
    }

    [Theory]
    [InlineData("Host")]
    [InlineData("-host")]
    [InlineData("")]
    public void Roles_follow_the_name_rules(string role)
    {
        Assert.Throws<ArgumentException>(() => Tickets(_key).Issue("quiz-1", role, TimeSpan.FromMinutes(5)));
    }

    private RoomTickets Tickets(string key) => new(Options.Create(new RoomTicketOptions { Key = key }), _time);
}
