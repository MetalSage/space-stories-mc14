using Content.Client.UserInterface.Controls;
using Content.Shared._Stories.Medical.Surgery;
using Robust.Client.UserInterface;
using Robust.Shared.Utility;

namespace Content.Client._Stories.Medical.Surgery;

public sealed partial class StoriesSurgeryRadialSystem : EntitySystem
{
    private static readonly ResPath DefaultIcon = new("_RMC14/Objects/Medical/Surgery/scalpel.rsi");

    [Dependency] private IUserInterfaceManager _ui = default!;

    private SimpleRadialMenu? _activeMenu;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeNetworkEvent<OpenSurgeryRadialEvent>(OnOpenRadial);
    }

    private void OnOpenRadial(OpenSurgeryRadialEvent ev)
    {
        _activeMenu?.Close();

        var menu = _ui.CreateWindow<SimpleRadialMenu>();
        var options = new List<RadialMenuOption>(ev.Options.Count);

        foreach (var opt in ev.Options)
        {
            options.Add(new RadialMenuActionOption<SurgeryStepId>(
                stepId =>
                {
                    RaisePredictiveEvent(new SelectSurgeryStepEvent(ev.Target, ev.Tool, ev.Zone, stepId));
                    menu.Close();
                },
                opt.StepId)
            {
                Sprite = new SpriteSpecifier.Rsi(DefaultIcon, "scalpel"),
                ToolTip = $"{opt.Name}: {opt.Description}",
            });
        }

        menu.SetButtons(options);
        menu.OpenOverMouseScreenPosition();
        _activeMenu = menu;
    }
}
