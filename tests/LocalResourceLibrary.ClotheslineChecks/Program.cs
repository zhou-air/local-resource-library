using LocalResourceLibrary.Core;
using Microsoft.Data.Sqlite;

namespace LocalResourceLibrary.ClotheslineChecks;

internal static partial class Program
{
    private static int assertions;

    private static int Main()
    {
        (string Name, Action Run)[] checks =
        [
            ("Explicit creation is durable, unique, virtual, and outside undo history", Creation),
            ("System project mutations are protected in Core and through shared SQLite", Protection),
            ("Pre-existing name collisions preserve every record and can be resolved", NameCollision),
            ("Mixed file, folder, image and URL mounting preserves context and other projects", Mounting),
            ("Invalid mixed imports and invalid IDs roll back complete batches", Atomicity),
            ("Independent service instances serialize first mount and deduplicate references", Concurrency),
            ("Undo and cross-process ABA conflicts preserve the fixed system project", History),
            ("Scoped polling, missing paths and resource removal remain safe", MissingAndPolling),
            ("Peek is immediate and non-interactive until continuous dwell plus opening completes", RevealTiming),
            ("Leaving resets dwell and direct reveal bypasses waiting", RevealCancellation),
            ("Interrupted transitions preserve position and velocity", RevealContinuity),
            ("Visible loads sag the rope, removal releases it, and waves settle", RopeLoads),
            ("Batched loads and long-running motion remain bounded with fixed anchors", RopeStability)
        ];
        var failed = 0;
        foreach (var (name, run) in checks)
        {
            try { run(); Console.WriteLine($"PASS {name}"); }
            catch (Exception exception) { failed++; Console.Error.WriteLine($"FAIL {name}\n{exception}"); }
        }
        Console.WriteLine($"{checks.Length - failed}/{checks.Length} checks passed; {assertions} assertions.");
        return failed == 0 ? 0 : 1;
    }

    private static void Creation()
    {
        using var f = new Fixture();
        Assert(f.Service.GetSnapshot(false).Projects.Count == 0, "Core construction alone leaves the project list unchanged");
        Assert(f.Service.GetClotheslineItems(false).Count == 0, "Read before desktop opt-in is empty");
        f.Service.EnableHistory = true;
        var project = f.Service.EnsureClotheslineProject();
        Assert(project.Id == ClotheslineProject.Id && project.Name == ClotheslineProject.Name, "stable system identity and display name");
        Assert(project.IsPinned && project.GroupId == null, "fixed pinned root entry");
        Assert(!f.Service.UndoState.CanUndo, "infrastructure creation is not undoable");
        Assert(f.Service.EnsureClotheslineProject() == project, "repeated ensure is idempotent");
        var restarted = f.NewService();
        Assert(restarted.EnsureClotheslineProject() == project, "restart retains the permanent ID");
        Assert(restarted.GetSnapshot(false).Projects.Count == 1, "exactly one project persists");
        Assert(Convert.ToInt32(f.Scalar("PRAGMA user_version;")) == 5, "schema stays compatible with version 5");
        Assert(!Directory.Exists(Path.Combine(f.Root, ClotheslineProject.Name)), "virtual project creates no resource directory");
        var ordinary = f.Service.CreateProject("normal");
        Assert(f.Service.Undo().Applied && f.Service.GetSnapshot(false).Projects.Single().Id == project.Id,
            "undoing ordinary creation leaves the system project");
        Assert(f.Service.Redo().Applied && f.Service.GetProject(ordinary.Id).Name == "normal", "ordinary redo still works");
    }

    private static void Protection()
    {
        using var f = new Fixture();
        Throws<InvalidOperationException>(() => f.Service.CreateProject(" 晾衣绳 "), "reserved name cannot be created before opt-in");
        var system = f.Service.EnsureClotheslineProject();
        var ordinary = f.Service.CreateProject("ordinary");
        var another = f.Service.CreateProject("another");
        var group = f.Service.CreateProjectGroup("group");
        f.Service.SetProjectPinned(ordinary.Id, true);
        f.Service.SetProjectPinned(another.Id, true);
        Throws<InvalidOperationException>(() => f.Service.DeleteProject(system.Id), "deletion rejected");
        Throws<InvalidOperationException>(() => f.Service.UpdateProject(system.Id, "renamed"), "legacy rename rejected");
        Throws<InvalidOperationException>(() => f.Service.PatchProject(system.Id, name: "renamed", description: "must not write"), "patch rename rejected atomically");
        Throws<InvalidOperationException>(() => f.Service.SetProjectPinned(system.Id, false), "unpin rejected");
        Throws<InvalidOperationException>(() => f.Service.MoveProjectToGroup(system.Id, group.Id), "group move rejected");
        Throws<InvalidOperationException>(() => f.Service.PatchProject(system.Id, groupId: group.Id), "patch group move rejected");
        Throws<InvalidOperationException>(() => f.Service.MoveProject(system.Id, ordinary.Id, true), "system reordering rejected");
        Throws<InvalidOperationException>(() => f.Service.MoveProject(ordinary.Id, system.Id, false), "reordering before the fixed row rejected");
        Throws<InvalidOperationException>(() => f.Service.PatchProject(ordinary.Id, name: ClotheslineProject.Name), "ordinary project cannot take system name");
        Assert(f.Service.GetProject(system.Id) == system, "failed mutations retain system context");
        f.Service.MoveProject(ordinary.Id, another.Id, true);
        Assert(f.Service.GetProject(system.Id).SortOrder == system.SortOrder, "ordinary reordering leaves system order untouched");
        f.Service.PatchProject(system.Id, description: "custom note", color: "blue", clearGroup: true);
        Assert(f.Service.GetProject(system.Id).Description == "custom note", "safe descriptive edits remain available");
        foreach (var sql in new[]
                 {
                     $"DELETE FROM Project WHERE id='{system.Id}';",
                     $"UPDATE Project SET name='other',name_key='OTHER' WHERE id='{system.Id}';",
                     $"UPDATE Project SET is_pinned=0 WHERE id='{system.Id}';",
                     $"UPDATE Project SET group_id='{group.Id}' WHERE id='{system.Id}';"
                 })
            Throws<SqliteException>(() => f.Sql(sql), "database guards reject older-client mutations");
        f.Service.DeleteProjectGroup(group.Id);
        f.Service.DeleteProject(ordinary.Id);
        Assert(f.Service.GetProject(system.Id).IsPinned, "unrelated project/group deletion is unaffected");
    }

    private static void NameCollision()
    {
        using var f = new Fixture();
        var original = f.Service.CreateProject("legacy");
        var item = f.Service.AddResource("file", f.File, alias: "keep alias", projectIds: [original.Id]).Item;
        f.Sql($"UPDATE Project SET name='晾衣绳',name_key='晾衣绳' WHERE id='{original.Id}';");
        Throws<InvalidOperationException>(() => f.Service.EnsureClotheslineProject(), "existing name collision reports a recoverable error");
        Assert(f.Service.GetProject(original.Id).Name == "晾衣绳", "ordinary project name and ID survive the collision");
        Assert(f.Service.GetSnapshot(false).Projects.Count == 1, "failed ensure does not insert an extra project");
        Assert(f.Service.GetResource(item.Id, false).Projects.Single().Id == original.Id, "existing associations survive");
        f.Service.PatchProject(original.Id, name: "previous shelf");
        var system = f.Service.EnsureClotheslineProject();
        Assert(system.Id != original.Id && f.Service.GetSnapshot(false).Projects.Count == 2, "user rename resolves collision without merging identities");
        Assert(f.Service.GetClotheslineItems(false).Count == 0, "ordinary membership is never silently migrated");
        f.AssertOriginals();
    }

    private static void Mounting()
    {
        using var f = new Fixture();
        var project = f.Service.CreateProject("work");
        var saved = f.Service.AddResource("file", f.File, "alias", "description", "note", [project.Id]).Item;
        var imported = f.Service.MountClotheslineReferences([f.File, f.Folder, f.Image, Fixture.Url, f.File, " " + Fixture.Url + " "]);
        Assert(imported.Items.Count == 4 && imported.Added == 3 && imported.Existing == 1, "mixed import deduplicates input and reuses existing records");
        Assert(imported.AddedMemberships == 4, "one shelf membership per resource");
        var mounted = f.Service.GetResource(saved.Id, false);
        Assert(mounted.Alias == "alias" && mounted.Description == "description" && mounted.Note == "note", "existing metadata is preserved");
        Assert(mounted.OpenCount == 0 && mounted.LastOpenedAt == null, "mounting does not open resources");
        Assert(mounted.Projects.Select(p => p.Id).ToHashSet().SetEquals([project.Id, ClotheslineProject.Id]), "old project and shelf share a single record");
        var duplicate = f.Service.MountClotheslineReferences([f.File.ToUpperInvariant(), Fixture.Url]);
        Assert(duplicate.Added == 0 && duplicate.AddedMemberships == 0, "repeat imports do not duplicate or rewrite memberships");
        Assert(f.Service.MountClotheslineItems([saved.Id, saved.Id]).AddedMemberships == 0, "existing-ID mounting is idempotent");
        Assert(f.NewService().GetClotheslineItems(false).Count == 4, "all cards survive process restart");
        var unmounted = f.Service.UnmountClotheslineItems([saved.Id, saved.Id]);
        Assert(unmounted.RemovedMemberships == 1, "take-down deduplicates IDs");
        var remaining = f.Service.GetResource(saved.Id, false);
        Assert(remaining.Projects.Single().Id == project.Id && remaining.Note == "note", "take-down preserves resource context and ordinary membership");
        Assert(f.Service.UnmountClotheslineItems([saved.Id]).RemovedMemberships == 0, "repeated take-down is harmless");
        f.Service.DeleteProject(project.Id);
        Assert(f.Service.GetResource(saved.Id, false).Projects.Count == 0, "ordinary project deletion still retains the item");
        f.AssertOriginals();
    }

    private static void Atomicity()
    {
        using var f = new Fixture();
        Throws<ArgumentException>(() => f.Service.MountClotheslineReferences([f.File, "relative.txt"]), "mixed invalid imports reject the batch");
        Assert(f.Service.GetSnapshot(false).Items.Count == 0, "earlier imports roll back");
        Assert(f.Service.GetProject(ClotheslineProject.Id).IsPinned, "infrastructure survives failed import");
        var saved = f.Service.AddResource("file", f.File).Item;
        Throws<KeyNotFoundException>(() => f.Service.MountClotheslineItems([saved.Id, "missing-id"]), "unknown ID rejects mount batch");
        Assert(f.Service.GetClotheslineItems(false).Count == 0, "known ID is not partly mounted");
        f.Service.MountClotheslineItems([saved.Id]);
        Throws<KeyNotFoundException>(() => f.Service.UnmountClotheslineItems([saved.Id, "missing-id"]), "unknown ID rejects take-down batch");
        Assert(f.Service.GetClotheslineItems(false).Single().Id == saved.Id, "known ID is not partly unmounted");
        f.Sql("CREATE TRIGGER reject_url BEFORE INSERT ON Item WHEN NEW.type='url' BEGIN SELECT RAISE(ABORT,'injected failure'); END;");
        Throws<SqliteException>(() => f.Service.MountClotheslineReferences([f.Folder, Fixture.Url]), "database error rejects complete mount batch");
        Assert(f.Service.GetSnapshot(false).Items.Count == 1, "database failure rolls back prior successful inserts");
        f.AssertOriginals();
    }

    private static void Concurrency()
    {
        using var f = new Fixture();
        var services = Enumerable.Range(0, 8).Select(_ => f.NewService()).ToArray();
        var tasks = services.Select(service => Task.Run(() => service.MountClotheslineReferences([f.File, f.Folder, Fixture.Url]))).ToArray();
        Task.WaitAll(tasks);
        Assert(tasks.Sum(task => task.Result.Added) == 3, "parallel clients register each physical/URL target once");
        Assert(tasks.Sum(task => task.Result.AddedMemberships) == 3, "parallel clients insert each membership once");
        Assert(f.Service.GetSnapshot(false).Projects.Count == 1, "concurrent first ensure creates one system project");
        Assert(f.Service.GetClotheslineItems(false).Count == 3, "all clients converge on the same card set");
        var record = f.Service.GetClotheslineItems(false).Single(item => item.Type == "file");
        var project = f.Service.CreateProject("unrelated");
        Task.WaitAll(Task.Run(() => services[0].UnmountClotheslineItems([record.Id])),
            Task.Run(() => services[1].AddToProject(record.Id, project.Id)));
        Assert(f.Service.GetResource(record.Id, false).Projects.Single().Id == project.Id, "concurrent shelf removal cannot erase unrelated add");
        f.AssertOriginals();
    }

    private static void History()
    {
        using var f = new Fixture();
        f.Service.EnableHistory = true;
        var imported = f.Service.MountClotheslineReferences([f.File, f.Folder]);
        Assert(f.Service.Undo().Applied && f.Service.GetSnapshot(false).Items.Count == 0, "one undo reverts an entire mount import");
        Assert(f.Service.GetProject(ClotheslineProject.Id).IsPinned, "undo never removes system infrastructure");
        Assert(f.Service.Redo().Applied && f.Service.GetClotheslineItems(false).Count == 2, "redo restores the same cards");
        var ids = imported.Items.Select(item => item.Id).ToArray();
        f.Service.UnmountClotheslineItems(ids);
        Assert(f.Service.Undo().Applied && f.Service.GetClotheslineItems(false).Count == 2, "take-down is one reversible membership operation");
        var external = f.NewService();
        external.UnmountClotheslineItems(ids);
        external.MountClotheslineItems(ids);
        var conflict = f.Service.Redo();
        Assert(!conflict.Applied && conflict.Conflict, "external remove/re-add invalidates stale history even with identical final membership");
        Assert(f.Service.GetClotheslineItems(false).Count == 2 && !f.Service.UndoState.CanUndo, "history conflict leaves current external cards intact");
        f.AssertOriginals();
    }

    private static void MissingAndPolling()
    {
        using var f = new Fixture();
        var tracker = new CountingPlatform();
        var scoped = new LibraryService(f.Database, tracker, new NoIdentity());
        var mounted = scoped.MountClotheslineReferences([f.File, Fixture.Url]).Items;
        scoped.AddResource("file", f.Image);
        tracker.Checked.Clear();
        Assert(scoped.GetClotheslineItems(false).Count == 2 && tracker.Checked.Count == 0, "lightweight polling does not probe file paths");
        scoped.GetClotheslineItems(true);
        Assert(tracker.Checked.SetEquals([f.File]), "path checks are restricted to mounted local files");
        File.Delete(f.File);
        var missing = scoped.GetClotheslineItems(true).Single(item => item.Type == "file");
        Assert(missing.IsMissing && missing.Target == f.File, "missing target remains a visible recoverable reference");
        Throws<FileNotFoundException>(() => scoped.Open(missing.Id), "missing resource cannot reach shell launch");
        Assert(tracker.OpenCalls == 0, "missing open produces no shell side effect");
        Assert(scoped.MountClotheslineReferences([f.File]).Added == 0, "existing missing reference can be mounted without recreation");
        scoped.UnmountClotheslineItems([missing.Id]);
        Assert(scoped.GetResource(missing.Id, false).IsMissing, "missing take-down preserves library metadata");
        var url = mounted.Single(item => item.IsUrl);
        scoped.RemoveFromLibrary(url.Id);
        Assert(scoped.GetClotheslineItems(false).Count == 0, "explicit library deletion disappears from the shelf");
        Assert(File.Exists(f.Image) && Directory.Exists(f.Folder), "unrelated originals remain available");
    }

    private static void Assert(bool condition, string message)
    {
        assertions++;
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Throws<T>(Action action, string message) where T : Exception
    {
        assertions++;
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"{message}: expected {typeof(T).Name}");
    }

    private sealed class Fixture : IDisposable
    {
        public const string Url = "https://example.test/resource?query=one#section";
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "LocalResourceLibrary.ClotheslineChecks", Guid.NewGuid().ToString("N"));
        public string Database => Path.Combine(Root, "library.db");
        public string File => Path.Combine(Root, "中文 sample.txt");
        public string Folder => Path.Combine(Root, "folder 目录");
        public string Image => Path.Combine(Folder, "photo.png");
        public LibraryService Service { get; }

        public Fixture()
        {
            Directory.CreateDirectory(Folder);
            System.IO.File.WriteAllText(File, "original file body");
            System.IO.File.WriteAllBytes(Image, [137, 80, 78, 71, 13, 10, 26, 10]);
            Service = NewService();
        }

        public LibraryService NewService() => new(Database, new CountingPlatform(), new NoIdentity());

        public object? Scalar(string sql)
        {
            using var connection = new SqliteConnection($"Data Source={Database};Foreign Keys=True");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar();
        }

        public void Sql(string sql) => Scalar(sql);

        public void AssertOriginals()
        {
            Assert(System.IO.File.ReadAllText(File) == "original file body", "source file content survives");
            Assert(Directory.Exists(Folder) && System.IO.File.Exists(Image), "folder and image survive");
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            var expectedParent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "LocalResourceLibrary.ClotheslineChecks"));
            var resolved = Path.GetFullPath(Root);
            if (!string.Equals(Path.GetDirectoryName(resolved), expectedParent, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Refusing cleanup outside this fixture's temporary directory.");
            Directory.Delete(resolved, true);
        }
    }

    private sealed class CountingPlatform : IResourcePlatform
    {
        public HashSet<string> Checked { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int OpenCalls { get; private set; }
        public bool FileExists(string path) { Checked.Add(path); return File.Exists(path); }
        public bool DirectoryExists(string path) { Checked.Add(path); return Directory.Exists(path); }
        public void Open(string path, string type) { OpenCalls++; throw new InvalidOperationException("Unexpected shell launch in data checks."); }
        public void OpenLocation(string path, string type) => throw new InvalidOperationException("Unexpected shell launch in data checks.");
        public void Move(string oldPath, string newPath, string type) => throw new InvalidOperationException("Unexpected physical move.");
    }

    private sealed class NoIdentity : IFileIdentityProvider
    {
        public FileIdentity? GetIdentity(string path) => null;
        public string? ResolvePath(FileIdentity identity) => null;
    }
}
