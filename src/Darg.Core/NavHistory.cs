namespace Darg.Core.Platform;

public sealed record NavPlace(string Project, string Section, string? Item = null);

public sealed class NavHistory(int limit = 100)
{
    readonly List<NavPlace> _places = [];
    int _at = -1;

    public NavPlace? Current => _at >= 0 ? _places[_at] : null;
    public bool CanGoBack => _at > 0;
    public bool CanGoForward => _at < _places.Count - 1;

    public void Visit(NavPlace place)
    {
        if (place == Current) return;
        _places.RemoveRange(_at + 1, _places.Count - _at - 1);
        if (Current is { Item: null } here && here.Project == place.Project && here.Section == place.Section)
        {
            _places[_at] = place;
            return;
        }
        _places.Add(place);
        if (_places.Count > limit) _places.RemoveAt(0);
        _at = _places.Count - 1;
    }

    public NavPlace? Back() => CanGoBack ? _places[--_at] : null;

    public NavPlace? Forward() => CanGoForward ? _places[++_at] : null;

    public void Landed(NavPlace place) { if (_at >= 0) _places[_at] = place; }
}
