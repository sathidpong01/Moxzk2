namespace Moxzk.Desktop.Settings;

public sealed record GoogleApiProfile(Guid Id, string Name)
{
    public const int MaxNameLength = 40;
    public const int MaxProfiles = 24;
    public static GoogleApiProfile Default { get; } = new(Guid.Empty, "ค่าเริ่มต้น");
    internal static GoogleApiProfile Development { get; } = new(new Guid("ffffffff-ffff-ffff-ffff-ffffffffffff"), "ทดสอบ (.env)");
    public override string ToString() => Name;
}
