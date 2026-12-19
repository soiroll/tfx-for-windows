using System.Xml.Linq;
using Xunit;

namespace Tfx.Tests;

public class MenuTemplateTests
{
    [Fact]
    public void MenuItemTemplate_HostsSubmenuItemsInPopup()
    {
        using var stream = typeof(MenuTemplateTests).Assembly.GetManifestResourceStream("Tfx.App.xaml");
        Assert.NotNull(stream);
        var document = XDocument.Load(stream);
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var style = Assert.Single(document.Descendants(wpf + "Style"),
            element => (string?)element.Attribute("TargetType") == "MenuItem");
        var template = Assert.Single(style.Descendants(wpf + "ControlTemplate"));

        var popup = Assert.Single(template.Descendants(wpf + "Popup"),
            element => (string?)element.Attribute(xaml + "Name") == "PART_Popup");
        Assert.Contains("IsSubmenuOpen", (string?)popup.Attribute("IsOpen"));
        Assert.Single(popup.Descendants(wpf + "ItemsPresenter"));

        var hasItems = Assert.Single(template.Descendants(wpf + "Trigger"),
            element => (string?)element.Attribute("Property") == "HasItems" &&
                (string?)element.Attribute("Value") == "True");
        Assert.Contains(hasItems.Elements(wpf + "Setter"), setter =>
            (string?)setter.Attribute("TargetName") == "SubmenuArrow" &&
            (string?)setter.Attribute("Property") == "Visibility" &&
            (string?)setter.Attribute("Value") == "Visible");
    }
}
