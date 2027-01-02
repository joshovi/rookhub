using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using RookHub.Api.Data;
using RookHub.Api.Models;
using RookHub.Api.Services;
using RookHub.Api.Services.Accounts;
using RookHub.Api.Services.Repertoires;
using Xunit;

namespace RookHub.Api.IntegrationTests;

public sealed class RepertoireGroupShareFixture() : MariaDbClassFixture("rgs", withApp: true);

/// <summary>Gruppenfreigabe von Repertoires durch die echte Pipeline gegen MariaDB: Recht am Endpunkt, jeder Lese- und
/// Schreibweg für Mitglied und Fremde, enthaltene Gruppe, Everyone, Entzug; Abfragezahl unabhängig von der Menge.</summary>
[Collection(ApiFactoryCollection.Name)]
public class RepertoireGroupShareApiTests(RepertoireGroupShareFixture fixture)
    : IAsyncLifetime, IClassFixture<RepertoireGroupShareFixture>
{
    public Task InitializeAsync() => fixture.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<(int Id, HttpClient Http)> UserAsync(string name, params string[] permissions)
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = new AppUser { Username = name, PasswordHash = "x" };
        db.AppUsers.Add(user);
        await db.SaveChangesAsync();
        if (permissions.Length > 0)
        {
            var role = new Role { Key = "r-" + name, Name = "Rolle " + name };
            foreach (var p in permissions) role.Permissions.Add(new RolePermission { Permission = p });
            db.Roles.Add(role);
            await db.SaveChangesAsync();
            db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = role.Id });
            await db.SaveChangesAsync();
            PermissionResolver.InvalidateAll();
        }
        var http = fixture.Factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            (await scope.ServiceProvider.GetRequiredService<AuthService>().IssueTokenAsync(user)).Token);
        return (user.Id, http);
    }

    private async Task<(int Rep, int File)> RepertoireAsync(int owner, string name = "Muster")
    {
        await using var db = fixture.Schema.NewContext();
        var rep = new Repertoire { UserId = owner, Name = name };
        db.Repertoires.Add(rep);
        await db.SaveChangesAsync();
        var file = new RepertoireFile { RepertoireId = rep.Id, FileName = "l.pgn", PgnContent = "1. e4 e5 2. Nf3 *", FileSize = 20 };
        db.RepertoireFiles.Add(file);
        await db.SaveChangesAsync();
        return (rep.Id, file.Id);
    }

    private async Task<(int Everyone, int Team, int Juniors)> GroupsAsync()
    {
        await using var db = fixture.Schema.NewContext();
        var all = new Group { Name = "Everyone", IsEveryone = true };
        var team = new Group { Name = "Team" };
        var juniors = new Group { Name = "Juniors" };
        db.Groups.AddRange(all, team, juniors);
        await db.SaveChangesAsync();
        db.GroupInclusions.Add(new GroupInclusion { GroupId = team.Id, IncludedGroupId = juniors.Id });
        await db.SaveChangesAsync();
        await GroupMembership.RebuildClosureAsync(db);
        return (all.Id, team.Id, juniors.Id);
    }

    private async Task JoinAsync(int user, int group)
    {
        await using var db = fixture.Schema.NewContext();
        db.UserGroups.Add(new UserGroup { UserId = user, GroupId = group });
        await db.SaveChangesAsync();
    }

    private static HttpRequestMessage Req(string method, string url, object? body = null) =>
        new(new HttpMethod(method), url) { Content = body is null ? null : JsonContent.Create(body) };

    private static (string, string, object?)[] Reading(int r, int f) =>
    [
        ("GET", $"/api/repertoires/{r}", null), ("GET", $"/api/repertoires/{r}/pgn", null),
        ("GET", $"/api/repertoires/{r}/files/{f}", null), ("GET", $"/api/repertoires/{r}/detected-colors", null),
        ("GET", $"/api/repertoires/{r}/flashcards", null), ("GET", $"/api/repertoires/{r}/training/lines", null),
        ("GET", $"/api/repertoires/{r}/training/config", null), ("GET", $"/api/repertoires/{r}/training/chessable-misses", null),
        ("GET", $"/api/repertoires/{r}/plans/chapters", null), ("GET", $"/api/repertoires/{r}/plans/rules", null),
        ("POST", $"/api/repertoires/{r}/training/line-review", new { lineKey = "k", correct = true }),
        ("PUT", $"/api/repertoires/{r}/training/chapter-colors", new { colors = new Dictionary<string, string> { ["A"] = "w" } }),
    ];

    private static (string, string, object?)[] Writing(int r, int f, int group) =>
    [
        ("PUT", $"/api/repertoires/{r}", new { name = "Neu" }), ("DELETE", $"/api/repertoires/{r}", null),
        ("DELETE", $"/api/repertoires/{r}/files/{f}", null), ("PUT", $"/api/repertoires/{r}/write-target", new { color = "w" }),
        ("PUT", $"/api/repertoires/{r}/training/config", new { levels = (object?)null }),
        ("POST", $"/api/repertoires/{r}/share-line", new { pgn = "1. e4 e5", title = "t" }),
        ("POST", $"/api/repertoires/{r}/convert-to-course", null),
        ("POST", $"/api/repertoires/{r}/share", new { recipientUserIds = new[] { 1 } }), ("GET", $"/api/repertoires/{r}/shares", null),
        ("GET", $"/api/repertoires/{r}/group-shares", null), ("DELETE", $"/api/repertoires/{r}/group-shares/{group}", null),
        ("POST", $"/api/repertoires/{r}/group-shares", new { groupIds = new[] { group } }),
        ("POST", $"/api/repertoires/{r}/own-lines", new { moves = new[] { "d4" } }),
    ];

    private static async Task AllRefusedAsync(HttpClient http, (string, string, object?)[] calls)
    {
        foreach (var (method, url, body) in calls)
        {
            var status = (await http.SendAsync(Req(method, url, body))).StatusCode;
            Assert.True(status is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest, $"{method} {url}: {status}");
        }
    }

    private static async Task<int[]> ListedAsync(HttpClient http) =>
        JsonNode.Parse(await http.GetStringAsync("/api/repertoires"))!.AsArray().Select(r => r!["id"]!.GetValue<int>()).ToArray();

    private static async Task<bool> InTreeAsync(HttpClient http, int rep)
    {
        var res = await http.PostAsJsonAsync("/api/repertoires/merged-tree",
            new { fen = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1", color = "w" });
        res.EnsureSuccessStatusCode();
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!["repertoires"]!.AsArray().Any(r => r!["id"]!.GetValue<int>() == rep);
    }

    [MySqlFact]
    public async Task GroupShare_WholeLifecycle()
    {
        var (everyone, team, juniors) = await GroupsAsync();
        var (ownerId, owner) = await UserAsync("trainer");
        var (memberId, member) = await UserAsync("mitglied");
        var (_, outsider) = await UserAsync("fremd");
        var (rep, file) = await RepertoireAsync(ownerId);
        await JoinAsync(memberId, juniors);
        var share = new { groupIds = new[] { team } };

        // Ohne Recht: 403, nichts ändert sich.
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync($"/api/repertoires/{rep}/group-shares", share)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/admin/groups/options")).StatusCode);
        Assert.Empty(await ListedAsync(member));
        await AllRefusedAsync(member, Reading(rep, file));

        // Recht an einer Rolle wirkt sofort.
        await using (var db = fixture.Schema.NewContext())
        {
            var role = new Role { Key = "coach", Name = "Coach" };
            role.Permissions.Add(new RolePermission { Permission = Permissions.RepertoiresShareGroups });
            db.Roles.Add(role);
            await db.SaveChangesAsync();
            db.UserRoles.Add(new UserRole { UserId = ownerId, RoleId = role.Id });
            await db.SaveChangesAsync();
        }
        PermissionResolver.InvalidateAll();
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/admin/groups/options")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync($"/api/repertoires/{rep}/group-shares", share)).StatusCode);

        // Mitglied über die enthaltene Gruppe: liest und trainiert, ändert nichts; der Fremde bekommt nichts.
        Assert.Equal([rep], await ListedAsync(member));
        Assert.True(await InTreeAsync(member, rep));
        foreach (var (method, url, body) in Reading(rep, file))
            Assert.True((await member.SendAsync(Req(method, url, body))).IsSuccessStatusCode, $"{method} {url}");
        var lookup = await member.PostAsJsonAsync("/api/repertoires/position-lookup",
            new { fen = "rnbqkbnr/pppp1ppp/8/4p3/4P3/8/PPPP1PPP/RNBQKBNR w KQkq - 0 2" });
        Assert.Contains("Muster", await lookup.Content.ReadAsStringAsync());
        // Die übrigen Suchwege (Linien-Speicher, Kommentare, Partienprüfung, Katalog-Liste) übersetzt MariaDB ebenfalls.
        const string afterE4E5 = "rnbqkbnr/pppp1ppp/8/4p3/4P3/8/PPPP1PPP/RNBQKBNR w KQkq - 0 2";
        foreach (var (url, body) in new (string, object)[]
                 {
                     ("position-tree", new { fen = afterE4E5 }), ("similar-positions", new { fen = afterE4E5 }),
                     ("position-comments", new { fen = afterE4E5, color = "w" }), ("game-check", new { from = "2026-01-01" }),
                 })
        {
            var res = await member.PostAsJsonAsync("/api/repertoires/" + url, body);
            Assert.True(res.IsSuccessStatusCode, $"{url}: {res.StatusCode}");
        }
        Assert.True((await member.GetAsync("/api/repertoires/training/decisions")).IsSuccessStatusCode);

        await AllRefusedAsync(member, Writing(rep, file, team));
        Assert.Empty(await ListedAsync(outsider));
        Assert.False(await InTreeAsync(outsider, rep));
        await AllRefusedAsync(outsider, Reading(rep, file));
        await AllRefusedAsync(outsider, Writing(rep, file, team));

        // Später beigetreten: sieht es von selbst.
        var (lateId, late) = await UserAsync("neu");
        Assert.Empty(await ListedAsync(late));
        await JoinAsync(lateId, team);
        Assert.Equal([rep], await ListedAsync(late));

        // Everyone.
        await owner.PostAsJsonAsync($"/api/repertoires/{rep}/group-shares", new { groupIds = new[] { everyone } });
        Assert.Equal([rep], await ListedAsync(outsider));

        // Recht entzogen: die Freigabe bleibt, widerrufen geht, neu freigeben nicht.
        await using (var db = fixture.Schema.NewContext())
        {
            db.UserRoles.RemoveRange(db.UserRoles.Where(u => u.UserId == ownerId));
            await db.SaveChangesAsync();
        }
        PermissionResolver.InvalidateAll();
        foreach (var g in new[] { team, everyone })
            Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/repertoires/{rep}/group-shares/{g}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync($"/api/repertoires/{rep}/group-shares", share)).StatusCode);
        Assert.Empty(await ListedAsync(member));
        Assert.Empty(await ListedAsync(outsider));
        await AllRefusedAsync(member, Reading(rep, file));
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        public int Count;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }

    [MySqlFact]
    public async Task ReadableQueries_ManyRepertoires_SameNumberOfCommands_AndDeleteCascades()
    {
        var (_, team, _) = await GroupsAsync();
        var (ownerId, _) = await UserAsync("viele");
        var (memberId, _) = await UserAsync("leser");
        await JoinAsync(memberId, team);

        async Task<(int Rows, int Commands)> ListAsync()
        {
            var counter = new CommandCounter();
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseMySql(fixture.Schema.ConnectionString, DbServerVersion.Current).AddInterceptors(counter).Options);
            var rows = await RepertoireAccess.ReadableBy(db, memberId)
                .Select(r => new { r.Id, Owner = r.User.Username, Files = r.Files.Count }).ToListAsync();
            return (rows.Count, counter.Count);
        }

        async Task AddSharedAsync(int n)
        {
            for (var i = 0; i < n; i++)
            {
                var (rep, _) = await RepertoireAsync(ownerId, "R" + i);
                await using var db = fixture.Schema.NewContext();
                db.RepertoireGroupAccesses.Add(new RepertoireGroupAccess { RepertoireId = rep, GroupId = team });
                await db.SaveChangesAsync();
            }
        }

        await AddSharedAsync(1);
        var one = await ListAsync();
        await AddSharedAsync(30);
        var many = await ListAsync();
        Assert.Equal((1, 31), (one.Rows, many.Rows));
        Assert.Equal(one.Commands, many.Commands);

        // Gruppe und Repertoire weg → Freigaben weg (Fremdschlüssel).
        await using (var db = fixture.Schema.NewContext())
        {
            await db.Repertoires.Where(r => r.Name == "R0").ExecuteDeleteAsync();
            Assert.Equal(29, await db.RepertoireGroupAccesses.CountAsync());   // zwei heißen R0
            await db.UserGroups.ExecuteDeleteAsync();
            await db.GroupInclusions.ExecuteDeleteAsync();
            await db.GroupClosures.ExecuteDeleteAsync();
            await db.Groups.Where(g => g.Id == team).ExecuteDeleteAsync();
            Assert.Equal(0, await db.RepertoireGroupAccesses.CountAsync());
        }
    }
}
