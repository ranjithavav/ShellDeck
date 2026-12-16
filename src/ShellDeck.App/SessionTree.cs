using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using ShellDeck.Core;

namespace ShellDeck.App;

public abstract class TreeNode : INotifyPropertyChanged
{
    private bool _isExpanded;
    private bool _isSelected;

    public abstract string Name { get; }

    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

public sealed class FolderNode(string path) : TreeNode
{
    public string Path { get; } = path;
    public override string Name => Path.Contains('/') ? Path[(Path.LastIndexOf('/') + 1)..] : Path;
    public ObservableCollection<TreeNode> Children { get; } = [];
}

public sealed class SessionNode(SavedSession session, string detail, bool isActive) : TreeNode
{
    public SavedSession Session { get; } = session;
    public override string Name => Session.Name;
    public string Detail { get; } = detail;
    public bool IsActive { get; } = isActive;
    public string ToolTip => $"{Session.Name}\n{Detail}";
}

/// <summary>Builds the sidebar tree from the store, optionally filtered by a search text.</summary>
public static class SessionTreeBuilder
{
    public static List<TreeNode> Build(SessionStore store, string filter, ISet<string> expandedFolders, IReadOnlySet<Guid> connected)
    {
        filter = filter.Trim();
        var filtering = filter.Length > 0;
        bool Matches(SavedSession s) => !filtering ||
            s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            s.Host.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            s.Folder.Contains(filter, StringComparison.OrdinalIgnoreCase);

        var folders = new Dictionary<string, FolderNode>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<TreeNode>();

        FolderNode GetFolder(string path)
        {
            if (folders.TryGetValue(path, out var existing)) return existing;
            var node = new FolderNode(path) { IsExpanded = filtering || expandedFolders.Contains(path) };
            folders[path] = node;
            var slash = path.LastIndexOf('/');
            if (slash < 0) roots.Add(node);
            else GetFolder(path[..slash]).Children.Add(node);
            return node;
        }

        if (!filtering)
            foreach (var f in store.Folders) GetFolder(f);

        foreach (var s in store.Sessions.Where(Matches))
        {
            var cred = store.FindCredential(s.CredentialId);
            var user = cred?.Username ?? s.Username;
            var target = s.Port == 22 ? s.Host : $"{s.Host}:{s.Port}";
            var node = new SessionNode(s, string.IsNullOrEmpty(user) ? target : $"{user}@{target}", connected.Contains(s.Id));
            if (s.Folder.Length == 0) roots.Add(node);
            else GetFolder(s.Folder).Children.Add(node);
        }

        Sort(roots);
        return roots;
    }

    private static void Sort(IList<TreeNode> nodes)
    {
        var sorted = nodes
            .OrderBy(n => n is FolderNode ? 0 : 1)
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        nodes.Clear();
        foreach (var n in sorted)
        {
            nodes.Add(n);
            if (n is FolderNode f) Sort(f.Children);
        }
    }
}
