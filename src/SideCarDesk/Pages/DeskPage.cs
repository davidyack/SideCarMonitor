using Microsoft.UI.Xaml;
using SideCarDesk.Services;

namespace SideCarDesk.Pages;

/// <summary>
/// A tile's page. The view is built once in code; <see cref="LoadAsync"/> runs when the page is shown and on
/// each refresh (every minute, the Refresh button, and coming back to the window) and redraws from the kiosk.
/// </summary>
public abstract class DeskPage(Desk desk)
{
    private UIElement? _view;

    protected Desk Desk { get; } = desk;
    protected KioskClient Client => Desk.Client;

    /// <summary>Shown in the top bar.</summary>
    public abstract string Title { get; }

    public UIElement View => _view ??= Build();

    protected abstract UIElement Build();

    public abstract Task LoadAsync();

    /// <summary>The page was left (stop timers, etc.).</summary>
    public virtual void Hidden() { }
}
