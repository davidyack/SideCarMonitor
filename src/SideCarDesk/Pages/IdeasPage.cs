using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SideCarDesk.Pages;

/// <summary>The Ideas tile: one ranked list of PMCollab opportunities and wild ideas from LinkedIn and X.</summary>
public sealed class IdeasPage(Desk desk) : DeskPage(desk)
{
    private readonly IdeasList _ideas = new(desk, null);

    public override string Title => "Ideas";

    protected override UIElement Build() => new ScrollViewer
    {
        Content = new StackPanel { Margin = new Thickness(24, 8, 24, 24), MaxWidth = 1100, Children = { _ideas.View } },
    };

    public override Task LoadAsync() => _ideas.LoadAsync();
}
