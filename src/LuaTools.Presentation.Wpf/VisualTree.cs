using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace LuaTools.Presentation;

/// <summary>
/// Visual-tree walks shared by the views: first-match DFS (<see cref="FindDescendant{T}"/>),
/// ancestor scan (<see cref="FindAncestor{T}"/>), and the dispatched "scroll back to top"
/// that paged lists run when the page changes.
/// </summary>
internal static class VisualTree
{
    /// <summary>Depth-first search for the first descendant of type <typeparamref name="T"/>
    /// that satisfies <paramref name="predicate"/> (null = first match of the type).</summary>
    public static T? FindDescendant<T>(DependencyObject root, Func<T, bool>? predicate = null)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && (predicate is null || predicate(match))) return match;
            if (FindDescendant(child, predicate) is { } found) return found;
        }
        return null;
    }

    /// <summary>Every descendant in depth-first order (visual-tree order == tab order for a
    /// flat panel). Does not yield <paramref name="root"/> itself.</summary>
    public static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var hit in Descendants(child))
                yield return hit;
        }
    }

    /// <summary>Walks up the visual tree to the first ancestor of type <typeparamref name="T"/>
    /// that satisfies <paramref name="predicate"/> (null = first match of the type). The element
    /// itself counts as its own first ancestor when it matches.</summary>
    public static T? FindAncestor<T>(DependencyObject current, Func<T, bool>? predicate = null)
        where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match && (predicate is null || predicate(match))) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    /// <summary>Scroll the first <see cref="ScrollViewer"/> under <paramref name="root"/> to offset 0.
    /// Posted at Background priority so it runs after the new page's items have been laid out
    /// (the ScrollViewer exists once the control is templated).</summary>
#pragma warning disable VSTHRD001 // DispatcherPriority.Background is required — the IUiMarshaller
    // seam has no priority knob; this is a layout-time post on the view's own dispatcher.
    public static void ScrollToTop(DependencyObject root) => _ = root.Dispatcher.InvokeAsync(() =>
    {
        if (FindDescendant<ScrollViewer>(root) is { } sv) sv.ScrollToTop();
    }, DispatcherPriority.Background);
#pragma warning restore VSTHRD001
}
