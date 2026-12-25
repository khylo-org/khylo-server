using System;
using System.Linq;
using Khylo.Controller.Entities;
using Khylo.Controller.Library;
using Khylo.Database.Implementations.Entities;
using Khylo.Model.Querying;
using Moq;
using Xunit;

namespace Khylo.Controller.Tests.Entities;

/// <summary>
/// The by-ids path of <see cref="Folder.GetItems"/>: it must keep only the items the user may see,
/// then count and page that filtered set. The regression it guards: filtering an already-paged result
/// under-counted the total and handed back short pages when ids were asked for together with a limit.
/// </summary>
[Collection("LibraryManagerTests")]
public class FolderGetItemsTests
{
    private static User MakeUser()
        => new User("tester", "auth-provider", "reset-provider") { Id = Guid.NewGuid() };

    [Fact]
    public void GetItems_ByIds_CountsOnlyVisibleItems_AndPagesFromTheWholeFilteredSet()
    {
        // Five items asked for, three of them visible.
        var items = new BaseItem[]
        {
            new VisibilityItem { Id = Guid.NewGuid(), Visible = true },
            new VisibilityItem { Id = Guid.NewGuid(), Visible = false },
            new VisibilityItem { Id = Guid.NewGuid(), Visible = true },
            new VisibilityItem { Id = Guid.NewGuid(), Visible = false },
            new VisibilityItem { Id = Guid.NewGuid(), Visible = true },
        };

        var libraryManager = new Mock<ILibraryManager>();
        // The real manager honours Limit/StartIndex. The fix clears them before fetching so that the
        // whole set comes back and the method filters, counts and pages it itself.
        libraryManager.Setup(x => x.GetItemsResult(It.IsAny<InternalItemsQuery>()))
            .Returns((InternalItemsQuery q) =>
            {
                Assert.Null(q.Limit);
                Assert.Null(q.StartIndex);
                return new QueryResult<BaseItem>(items);
            });
        BaseItem.LibraryManager = libraryManager.Object;

        var folder = new Folder { Id = Guid.NewGuid(), Path = "/libraries/movies" };
        var query = new InternalItemsQuery(MakeUser())
        {
            ItemIds = items.Select(i => i.Id).ToArray(),
            StartIndex = 1,
            Limit = 1,
        };

        var result = folder.GetItems(query);

        // The total is the count of visible items, not the raw five and not the page size.
        Assert.Equal(3, result.TotalRecordCount);
        // The index the caller asked to start at is preserved, not reset or dropped.
        Assert.Equal(1, result.StartIndex);
        // Skip one visible item and take one: the page is the second visible item, drawn from the
        // filtered set rather than from a page that still held invisible items.
        var secondVisible = items.Cast<VisibilityItem>().Where(i => i.Visible).ElementAt(1);
        Assert.Equal(new[] { secondVisible.Id }, result.Items.Select(i => i.Id));
    }

    [Fact]
    public void GetItems_ByIds_WithoutAUser_IsNotFiltered()
    {
        // An api-key caller has no user and is intentionally left unfiltered.
        var items = new BaseItem[]
        {
            new VisibilityItem { Id = Guid.NewGuid(), Visible = false },
            new VisibilityItem { Id = Guid.NewGuid(), Visible = false },
        };

        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(x => x.GetItemsResult(It.IsAny<InternalItemsQuery>()))
            .Returns(new QueryResult<BaseItem>(items));
        BaseItem.LibraryManager = libraryManager.Object;

        var folder = new Folder { Id = Guid.NewGuid(), Path = "/libraries/movies" };
        var query = new InternalItemsQuery
        {
            ItemIds = items.Select(i => i.Id).ToArray(),
        };

        var result = folder.GetItems(query);

        Assert.Equal(2, result.Items.Count);
    }

    // Visibility is the only thing these tests vary, so the item overrides just that.
    private sealed class VisibilityItem : Folder
    {
        public bool Visible { get; init; }

        public override bool IsVisibleStandalone(User user) => Visible;
    }
}
