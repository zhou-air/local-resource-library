namespace LocalResourceLibrary.Core;

/// <summary>The desktop shelf is a virtual project; its resources keep their ordinary Item IDs.</summary>
public static class ClotheslineProject
{
    public const string Id = "26b4d4ba0f1245d7bf79321f7e014e11";
    public const string Name = "晾衣绳";

    public static bool Is(Project project) => project.Id == Id;
    public static bool IsId(string? projectId) => projectId == Id;
}
