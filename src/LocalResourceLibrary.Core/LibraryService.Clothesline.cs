using Microsoft.Data.Sqlite;
using static LocalResourceLibrary.Core.LibraryRepository;

namespace LocalResourceLibrary.Core;

public sealed partial class LibraryService
{
    /// <summary>
    /// Explicit desktop opt-in. Creation is infrastructure, never a session undo command.
    /// No file/directory is created for the project and the database stays at schema version 5.
    /// </summary>
    public Project EnsureClotheslineProject()
    {
        lock (gate)
        {
            using var connection = repository.Connect();
            using var transaction = connection.BeginTransaction();
            var sameNameId = Scalar(connection, transaction, "SELECT id FROM Project WHERE name_key=$name;",
                ("$name", ClotheslineProject.Name)) as string;
            if (sameNameId != null && sameNameId != ClotheslineProject.Id)
                throw new InvalidOperationException("已有普通项目名为“晾衣绳”。其内容和项目 ID 已保留；请先为该普通项目更名，再重新启用桌面晾衣绳。");
            var current = ReadProject(connection, transaction, ClotheslineProject.Id);
            if (current != null && current.Name != ClotheslineProject.Name)
                throw new InvalidOperationException("晾衣绳保留项目 ID 已被其他项目占用。未修改现有数据，请先检查该项目。");
            if (current == null)
                Execute(connection, transaction, """
                    INSERT INTO Project(id,name,name_key,description,is_pinned,sort_order,color,group_id)
                    VALUES($id,$name,$name,'桌面文件、文件夹和网址的临时中转站；仅保存资源引用。',1,-1,'default',NULL);
                    """, ("$id", ClotheslineProject.Id), ("$name", ClotheslineProject.Name));
            else if (!current.IsPinned || current.GroupId != null)
                Execute(connection, transaction,
                    "UPDATE Project SET is_pinned=1,group_id=NULL WHERE id=$id;", ("$id", ClotheslineProject.Id));

            // These additive guards also protect against older MCP binaries sharing schema 5.
            // A stale undo that would delete/rename/unpin this infrastructure row becomes a
            // normal history conflict instead of silently breaking the desktop entry point.
            Execute(connection, transaction, $"""
                CREATE TRIGGER IF NOT EXISTS ClotheslineProject_protect_delete BEFORE DELETE ON Project
                    WHEN OLD.id='{ClotheslineProject.Id}'
                    BEGIN SELECT RAISE(ABORT,'The clothesline system project cannot be deleted'); END;
                CREATE TRIGGER IF NOT EXISTS ClotheslineProject_protect_update BEFORE UPDATE ON Project
                    WHEN OLD.id='{ClotheslineProject.Id}' AND
                        (NEW.name IS NOT '{ClotheslineProject.Name}' OR NEW.name_key IS NOT '{ClotheslineProject.Name}'
                         OR NEW.is_pinned IS NOT 1 OR NEW.group_id IS NOT NULL)
                    BEGIN SELECT RAISE(ABORT,'The clothesline system project must retain its name and pinned location'); END;
                """);
            var project = ReadProject(connection, transaction, ClotheslineProject.Id)!;
            transaction.Commit();
            return project;
        }
    }

    /// <summary>The common entry point for file drops, URLs, and future command-line/IPC integrations.</summary>
    public ResourceImportResult MountClotheslineReferences(IEnumerable<string> targets)
    {
        EnsureClotheslineProject();
        return ImportReferences(targets, ClotheslineProject.Id);
    }

    /// <summary>Mount existing records without changing metadata or other project memberships.</summary>
    public ResourceReferenceResult MountClotheslineItems(IEnumerable<string> itemIds)
    {
        EnsureClotheslineProject();
        return ChangeResourceProjectsBatch(itemIds, addProjectIds: [ClotheslineProject.Id]);
    }

    /// <summary>Remove only shelf memberships. Records, other projects, and original files survive.</summary>
    public ResourceReferenceResult UnmountClotheslineItems(IEnumerable<string> itemIds)
    {
        EnsureClotheslineProject();
        return ChangeResourceProjectsBatch(itemIds, removeProjectIds: [ClotheslineProject.Id]);
    }

    /// <summary>Read only mounted items; polling never scans paths of unrelated resources.</summary>
    public IReadOnlyList<ResourceItem> GetClotheslineItems(bool checkPaths = true)
    {
        lock (gate)
        {
            using var connection = repository.Connect();
            using var transaction = connection.BeginTransaction(deferred: true);
            var ids = new List<string>();
            using (var command = Command(connection, transaction, """
                       SELECT Item.id FROM Item JOIN ProjectItem ON ProjectItem.item_id=Item.id
                       WHERE ProjectItem.project_id=$project ORDER BY Item.created_at,Item.id;
                       """, ("$project", ClotheslineProject.Id)))
            using (var reader = command.ExecuteReader())
                while (reader.Read()) ids.Add(reader.GetString(0));
            var items = ids.Select(id => RequireItem(connection, transaction, id))
                .Select(item => checkPaths ? item with { IsMissing = !Exists(item.Target, item.Type) } : item).ToArray();
            transaction.Commit();
            return items;
        }
    }

    private static void ProtectClotheslineProject(string id, string? name = null, bool? pinned = null,
        string? groupId = null, bool delete = false, bool move = false)
    {
        if (!ClotheslineProject.IsId(id)) return;
        if (delete) throw new InvalidOperationException("晾衣绳是固定系统项目，不能删除；可取下其中的资源。");
        if (name != null && name != ClotheslineProject.Name)
            throw new InvalidOperationException("晾衣绳是固定系统项目，不能重命名。");
        if (pinned == false) throw new InvalidOperationException("晾衣绳是固定系统项目，不能取消置顶。");
        if (groupId != null || move) throw new InvalidOperationException("晾衣绳是固定系统项目，不能移动位置或分组。");
    }
}
