using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Threading;
using BACprobe.Core.Search;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BACprobe.App;

/// <summary>
/// What a <see cref="FilterBox"/> shows and edits: the text, the "n of m" count, and whether nothing matches. One per list.
/// The text is never saved: it lives as long as the view model.
/// </summary>
public abstract partial class ListFilter : ObservableObject
{
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private string _countText = "";
    [ObservableProperty] private bool _noMatches;

    /// <summary>Text is typed (whitespace does not count).</summary>
    public abstract bool HasText { get; }

    [RelayCommand]
    public void Clear() => Text = "";
}

/// <summary>
/// The filter over one list's default collection view (the view the list shows, so grouping, sorting and live filtering set up
/// elsewhere stay). Matching is <see cref="TextFilter"/> on the fields the list names. The filter runs when the text changes,
/// or when the owner calls <see cref="Reapply"/>; never because a row's value changed. Rows added later are checked as they arrive
/// (that is the collection view's own rule), and the count follows the view, including rows live filtering moves in or out.
/// </summary>
public sealed class ListFilter<T> : ListFilter where T : class
{
    private readonly ICollectionView _view;
    private readonly ObservableCollection<T> _source;
    private readonly Func<T, IEnumerable<string?>> _fields;
    private Func<T, bool>? _also;
    private TextFilter _query = TextFilter.Empty;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private bool _recountPosted;

    /// <param name="items">The list's items.</param>
    /// <param name="fields">The text of a row the filter looks in: only what does not change by itself (names, numbers, addresses),
    /// so a live value can never make a row jump out of the list.</param>
    public ListFilter(ObservableCollection<T> items, Func<T, IEnumerable<string?>> fields)
    {
        _source = items;
        _fields = fields;
        _view = CollectionViewSource.GetDefaultView(items);
        ((INotifyCollectionChanged)_view).CollectionChanged += (_, _) => PostRecount();
        // The view says nothing about a row added or removed that the filter hides, but the "of m" still changes.
        items.CollectionChanged += (_, _) => PostRecount();
    }

    public override bool HasText => !_query.IsEmpty;

    /// <summary>The row passes the text filter and the list's own filter, i.e. the list shows it.</summary>
    public bool Passes(T item) => _query.Matches(_fields(item)) && (_also is null || _also(item));

    /// <summary>The row passes the text filter alone.</summary>
    public bool MatchesText(T item) => _query.Matches(_fields(item));

    /// <summary>The rows the list shows, in the source's order.</summary>
    public IEnumerable<T> Shown => _view.Cast<T>();

    /// <summary>
    /// A second, list-specific filter on top of the text (the object list's Show box). Null shows every row the text matches.
    /// </summary>
    public void SetAlso(Func<T, bool>? also)
    {
        _also = also;
        Reapply();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName != nameof(Text)) return;
        var q = TextFilter.Parse(Text);
        if (q.SameAs(_query)) return; // a space typed, or the case changed: the same rows, so leave the list alone
        _query = q;
        Reapply();
    }

    /// <summary>Filter the list again (the text or the list's own filter changed).</summary>
    public void Reapply()
    {
        _view.Filter = _query.IsEmpty && _also is null ? null : o => o is T t && Passes(t);
        Recount();
    }

    private bool _reapplyPosted;

    /// <summary>Filter again once the current burst of changes is over (a scan filling in a thousand devices' names re-filters once, not a thousand times).</summary>
    public void ReapplySoon()
    {
        if (_reapplyPosted) return;
        _reapplyPosted = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _reapplyPosted = false;
            Reapply();
        });
    }

    // A list loading a thousand rows changes the view a thousand times: count once, after they are in.
    private void PostRecount()
    {
        if (_recountPosted) return;
        _recountPosted = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _recountPosted = false;
            Recount();
        });
    }

    private void Recount()
    {
        var total = _source.Count;
        var shown = _view is CollectionView cv ? cv.Count : _view.Cast<object>().Count();
        // "No matches. Clear the filter" only when clearing the text would bring rows back: not when the list's own filter (Show) hides them all.
        var noMatches = TextFilter.NoMatches(shown, total, HasText) && (_also is null || _source.Any(_also));
        CountText = noMatches ? "" : TextFilter.CountText(shown, total, HasText || _also is not null);
        NoMatches = noMatches;
        OnPropertyChanged(nameof(HasText));
    }
}
