using Moxzk.Desktop.Editing;

namespace Moxzk.Smoke;

internal static class HardTestFixtures
{
    internal const int PageCount = 31;
    internal static string Page(int number) => Path.Combine("tests", "fixtures", "Image for hard test", $"{number}.png");

    internal static string[] Chapter() => Enumerable.Range(1, PageCount).Select(Page).ToArray();

    // Keep compact UI tests to four pages spread across the owner-supplied chapter.
    internal static string[] Sample() => [Page(1), Page(10), Page(20), Page(31)];

    // Source-pixel coordinates checked on the original 1441 by 2048 first page.
    internal static (SourceRegion Region, string Text)[] Dialogue() =>
    [
        (new(Guid.NewGuid(), 424, 318, 159, 145), "THE BOSS HAS BEEN REAL WORKED UP LATELY, Y'KNOW?"),
        (new(Guid.NewGuid(), 61, 1584, 149, 91), "WHAT ABOUT THE CHAIRMAN?"),
        (new(Guid.NewGuid(), 960, 1431, 152, 113), "MAAAN, I'M TELLIN' YOU, IT'S NO JOKE!")
    ];
}
