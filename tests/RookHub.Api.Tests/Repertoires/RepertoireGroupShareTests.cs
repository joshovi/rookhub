using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using RookHub.Api.Data;
using RookHub.Api.Exceptions;
using RookHub.Api.Models;
using RookHub.Api.Services.Accounts;
using RookHub.Api.Services.Repertoires;
using RookHub.Api.Services.Social;
using RookHub.Api.Services.UserVideos;

namespace RookHub.Api.Tests.Repertoires;

/// <summary>Freigabe eigener Repertoires für Gruppen und „Everyone" (Rechte am Endpunkt prüft der HTTP-Test).</summary>
public class RepertoireGroupShareTests : IDisposable
{
    private const int Owner = 1, Member = 2, Outsider = 3;
    private readonly AppDbContext _db;
    private readonly RepertoireService _svc;
    private readonly RepertoireLineSource _lines;

    public RepertoireGroupShareTests()
    {
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var notifications = new NotificationService(_db);
        var cache = new MemoryCache(new MemoryCacheOptions());
        _svc = new RepertoireService(_db, new RepertoireAnalyzeService(_db, cache), new FriendService(_db, notifications), notifications);
        _lines = new RepertoireLineSource(_db, cache);
        foreach (var (id, name) in new[] { (Owner, "owner"), (Member, "member"), (Outsider, "outsider") })
            _db.AppUsers.Add(new AppUser { Id = id, Username = name, PasswordHash = "x" });
        _db.Groups.AddRange(new Group { Id = 1, Name = "Everyone", IsEveryone = true }, new Group { Id = 2, Name = "Team" },
            new Group { Id = 3, Name = "Juniors" });
        _db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    private async Task<int> SeedAsync()
    {
        var rep = new Repertoire { UserId = Owner, Name = "Muster" };
        _db.Repertoires.Add(rep);
        await _db.SaveChangesAsync();
        _db.RepertoireFiles.Add(new RepertoireFile { RepertoireId = rep.Id, FileName = "chessable-77.pgn", PgnContent = "1. e4 e5 *", FileSize = 10 });
        await _db.SaveChangesAsync();
        return rep.Id;
    }

    private async Task JoinAsync(int userId, int groupId)
    {
        _db.UserGroups.Add(new UserGroup { UserId = userId, GroupId = groupId });
        await _db.SaveChangesAsync();
    }

    [Fact]
    public async Task ReadableBy_WithoutGroupShare_IsUnchanged()
    {
        var id = await SeedAsync();
        await JoinAsync(Member, 2);

        Assert.False(await _svc.CanAccessAsync(id, Member));
        Assert.Empty(await _svc.GetAllAsync(Member));
        await Assert.ThrowsAsync<NotFoundException>(() => _svc.GetByIdAsync(id, Member));
    }

    [Fact]
    public async Task GroupShare_MemberReads_OutsiderDoesNot_LaterMemberAndLeaver()
    {
        var id = await SeedAsync();
        await _svc.ShareWithGroupsAsync(Owner, id, [2]);
        Assert.False(await _svc.CanAccessAsync(id, Member));
        Assert.Empty(await _lines.GetGamesAsync(Member, default));

        await JoinAsync(Member, 2);
        var shared = Assert.Single(await _svc.GetAllAsync(Member));
        Assert.True(shared.IsShared);
        Assert.False(shared.UseForExtension);
        Assert.Equal("owner", shared.SharedByUsername);
        Assert.Single(await _lines.GetGamesAsync(Member, default));   // der Linien-Speicher merkt den Beitritt
        Assert.False((await _svc.GetByIdAsync(id, Member)).IsOwner);
        Assert.False(await _svc.CanAccessAsync(id, Outsider));

        _db.UserGroups.RemoveRange(_db.UserGroups.Where(g => g.UserId == Member));
        await _db.SaveChangesAsync();
        Assert.False(await _svc.CanAccessAsync(id, Member));
        Assert.Empty(await _lines.GetGamesAsync(Member, default));    // und den Austritt
    }

    [Fact]
    public async Task GroupShare_IncludedGroup_Counts()
    {
        var id = await SeedAsync();
        _db.GroupInclusions.Add(new GroupInclusion { GroupId = 2, IncludedGroupId = 3 });
        await _db.SaveChangesAsync();
        await GroupMembership.RebuildClosureAsync(_db);
        await JoinAsync(Member, 3);

        await _svc.ShareWithGroupsAsync(Owner, id, [2]);

        Assert.True(await _svc.CanAccessAsync(id, Member));
        Assert.False(await _svc.CanAccessAsync(id, Outsider));
    }

    [Fact]
    public async Task GroupShare_Everyone_AndPersonShare_ListedOnce_RevokeByOwnerOrAdminOnly()
    {
        var id = await SeedAsync();
        _db.RepertoireShares.Add(new RepertoireShare { RepertoireId = id, OwnerId = Owner, RecipientId = Member });
        await _db.SaveChangesAsync();
        var shares = await _svc.ShareWithGroupsAsync(Owner, id, [1, 1]);
        await _svc.ShareWithGroupsAsync(Owner, id, [1]);   // idempotent

        Assert.True(Assert.Single(shares).IsEveryone);
        Assert.Single(await _svc.GetAllAsync(Member));
        Assert.True(await _svc.CanAccessAsync(id, Outsider));
        await Assert.ThrowsAsync<ForbiddenException>(() => _svc.UnshareGroupAsync(Outsider, id, 1, isAdmin: false));
        await Assert.ThrowsAsync<ForbiddenException>(() => _svc.GetGroupSharesAsync(Outsider, id, isAdmin: false));

        await _svc.UnshareGroupAsync(Outsider, id, 1, isAdmin: true);
        Assert.False(await _svc.CanAccessAsync(id, Outsider));
        Assert.True(await _svc.CanAccessAsync(id, Member));   // die persönliche bleibt
        Assert.Empty(await _db.Notifications.ToListAsync());
    }

    [Fact]
    public async Task ShareWithGroups_ForeignRepertoireOrUnknownGroup_Rejected()
    {
        var id = await SeedAsync();
        await Assert.ThrowsAsync<ForbiddenException>(() => _svc.ShareWithGroupsAsync(Outsider, id, [1]));
        await Assert.ThrowsAsync<NotFoundException>(() => _svc.ShareWithGroupsAsync(Owner, id, [2, 99]));
        Assert.Empty(await _db.RepertoireGroupAccesses.ToListAsync());
    }

    [Fact]
    public async Task GroupShare_DoesNotOpenVideos_PersonShareStillDoes()
    {
        var id = await SeedAsync();
        await _svc.ShareWithGroupsAsync(Owner, id, [1]);
        Assert.Empty(await UserVideoAccess.SharedCoursesAsync(_db, Member, default));

        _db.RepertoireShares.Add(new RepertoireShare { RepertoireId = id, OwnerId = Owner, RecipientId = Member });
        await _db.SaveChangesAsync();
        Assert.Single(await UserVideoAccess.SharedCoursesAsync(_db, Member, default));
    }

    [Fact]
    public async Task Delete_Repertoire_RemovesGroupShares()
    {
        var id = await SeedAsync();
        await _svc.ShareWithGroupsAsync(Owner, id, [1, 2]);

        await _svc.DeleteAsync(id, Owner);

        Assert.Empty(await _db.RepertoireGroupAccesses.ToListAsync());
    }

    [Fact]
    public void ShareGroupsPermission_ExistsAndOnlyAdminHasItByDefault()
    {
        Assert.Equal("repertoires.share-groups", Permissions.RepertoiresShareGroups);
        Assert.Contains(Permissions.RepertoiresShareGroups, Permissions.All);
    }
}
