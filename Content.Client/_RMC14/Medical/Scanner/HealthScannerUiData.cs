using System.Globalization;
using Content.Client._RMC14.Medical.HUD;
using Content.Client.Atmos.Rotting;
using Content.Client.Message;
using Content.Shared._RMC14.Chemistry.Reagent;
using Content.Shared._RMC14.Marines.Skills;
using Content.Shared._RMC14.Medical.HUD;
using Content.Shared._RMC14.Medical.HUD.Components;
using Content.Shared._RMC14.Medical.HUD.Systems;
using Content.Shared._RMC14.Medical.Scanner;
using Content.Shared._RMC14.Medical.Unrevivable;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.FixedPoint;
using Content.Shared.IdentityManagement;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Temperature;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Client._RMC14.Medical.Scanner;

public sealed partial class HealthScannerUiData
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private ISharedPlayerManager _player = default!;
    [Dependency] private IPrototypeManager _protoManager = default!;

    private HealthScannerWindow? _holocardWindow;
    private NetEntity _lastTarget;

    private readonly ShowHolocardIconsSystem _holocardIcons;
    private readonly MobStateSystem _mob;
    private readonly MobThresholdSystem _mobThresholds;
    private readonly RMCReagentSystem _rmcReagent;
    private readonly RottingSystem _rot;
    private readonly SkillsSystem _skills;
    private readonly RMCUnrevivableSystem _unrevivable;

    private readonly Dictionary<EntProtoId<SkillDefinitionComponent>, int> _bloodPackSkill = new() { ["RMCSkillSurgery"] = 1 };
    private readonly Dictionary<EntProtoId<SkillDefinitionComponent>, int> _defibSkill = new() { ["RMCSkillMedical"] = 2 };
    private readonly Dictionary<EntProtoId<SkillDefinitionComponent>, int> _larvaSurgerySkill = new() { ["RMCSkillSurgery"] = 2 };

    private static readonly ProtoId<DamageGroupPrototype> BruteGroup = "Brute";
    private static readonly ProtoId<DamageGroupPrototype> BurnGroup = "Burn";
    private static readonly ProtoId<DamageGroupPrototype> ToxinGroup = "Toxin";
    private static readonly ProtoId<DamageGroupPrototype> AirlossGroup = "Airloss";
    private static readonly ProtoId<DamageGroupPrototype> GeneticGroup = "Genetic";

    public HealthScannerUiData()
    {
        IoCManager.InjectDependencies(this);

        _holocardIcons = _entities.System<ShowHolocardIconsSystem>();
        _mob = _entities.System<MobStateSystem>();
        _mobThresholds = _entities.System<MobThresholdSystem>();
        _rmcReagent = _entities.System<RMCReagentSystem>();
        _rot = _entities.System<RottingSystem>();
        _skills = _entities.System<SkillsSystem>();
        _unrevivable = _entities.System<RMCUnrevivableSystem>();
    }

    public void PopulateHealthScan(HealthScannerWindow window, HealthScanState uiState)
    {
        if (_entities.GetEntity(uiState.Target) is not { Valid: true } target)
            return;

        _lastTarget = uiState.Target;

        window.PatientLabel.Text = Loc.GetString("rmc-health-analyzer-patient", ("name", Identity.Name(target, _entities, _player.LocalEntity)));

        AddGroup(uiState.Damage, uiState.HasUntreatedBrute, window.BruteLabel, Color.FromHex("#DF3E3E"), BruteGroup, Loc.GetString("rmc-health-analyzer-brute"));
        AddGroup(uiState.Damage, uiState.HasUntreatedBurn, window.BurnLabel, Color.FromHex("#FFB833"), BurnGroup, Loc.GetString("rmc-health-analyzer-burn"));
        AddGroup(uiState.Damage, false, window.ToxinLabel, Color.FromHex("#25CA4C"), ToxinGroup, Loc.GetString("rmc-health-analyzer-toxin"));
        AddGroup(uiState.Damage, false, window.OxygenLabel, Color.FromHex("#2E93DE"), AirlossGroup, Loc.GetString("rmc-health-analyzer-oxygen"));

        if (_protoManager.TryIndex<DamageGroupPrototype>(GeneticGroup, out var geneticProto) && uiState.Damage.TryGetDamageInGroup(geneticProto, out var genetic) && genetic > 0)
        {
            window.CloneBox.Visible = true;
            AddGroup(uiState.Damage, false, window.CloneLabel, Color.FromHex("#02c9c0"), GeneticGroup, Loc.GetString("rmc-health-analyzer-clone"));
        }
        else
        {
            window.CloneBox.Visible = false;
        }

        var isPermaDead = false;

        if (_mobThresholds.TryGetIncapThreshold(target, out var threshold))
        {
            var damage = threshold.Value - uiState.Damage.GetTotal();
            window.HealthBar.MinValue = 0;
            window.HealthBar.MaxValue = 100;

            if (_unrevivable.IsPermaDead(target))
            {
                isPermaDead = true;
                window.HealthBar.Value = 100;
                window.HealthBar.ModulateSelfOverride = Color.Red;
                window.HealthBarText.Text = Loc.GetString("rmc-health-analyzer-permadead");
            }
            else
            {
                window.HealthBar.ModulateSelfOverride = null;
                // Scale negative values with how close to death we are - if we have a different crit and dead state
                if (damage < 0 && _mobThresholds.TryGetDeadThreshold(target, out var deadThreshold) &&
                    deadThreshold != threshold)
                    threshold = deadThreshold - threshold;

                var healthValue = damage.Float() / threshold.Value.Float() * 100f;
                window.HealthBar.Value = healthValue;

                var healthString = MathHelper.CloseTo(healthValue, 100) ? "100%" : $"{healthValue:F2}%";
                window.HealthBarText.Text = Loc.GetString("rmc-health-analyzer-healthy", ("percent", healthString));
            }
        }

        window.ChangeHolocardButton.Text = Loc.GetString("ui-health-scanner-holocard-change");
        if (_holocardWindow != window)
        {
            _holocardWindow = window;
            window.ChangeHolocardButton.OnPressed += _ => RequestOpenHolocardUi(_lastTarget);
        }

        if (_player.LocalEntity is { } viewer &&
            _skills.HasSkill(viewer, HolocardSystem.SkillType, HolocardSystem.MinimumRequiredSkill))
        {
            window.ChangeHolocardButton.Disabled = false;
            window.ChangeHolocardButton.ToolTip = "";
        }
        else
        {
            window.ChangeHolocardButton.Disabled = true;
            window.ChangeHolocardButton.ToolTip = Loc.GetString("ui-holocard-change-insufficient-skill");
        }

        if (_entities.TryGetComponent(target, out HolocardStateComponent? holocardComponent) &&
            _holocardIcons.TryGetDescription((target, holocardComponent), out var description) &&
            _holocardIcons.TryGetHolocardColor((target, holocardComponent), out var color))
        {
            window.HolocardDescription.Text = description;
            if (window.HolocardPanel.PanelOverride is StyleBoxFlat panel)
                panel.BackgroundColor = color.Value;
        }
        else
        {
            window.HolocardDescription.Text = Loc.GetString("hc-none-description");
            window.HolocardPanel.ModulateSelfOverride = null;
            if (window.HolocardPanel.PanelOverride is StyleBoxFlat panel)
                panel.BackgroundColor = Color.Transparent;
        }

        window.ChemicalsContainer.RemoveAllChildren();

        var anyChemicals = false;
        var anyUnknown = false;
        if (uiState.Chemicals != null)
        {
            foreach (var reagent in uiState.Chemicals.Contents)
            {
                if (!_rmcReagent.TryIndex(reagent.Reagent, out var prototype))
                    continue;

                if (prototype.Unknown && uiState.DetailLevel < HealthScanDetailLevel.BodyScan)
                {
                    // TODO RMC14 these shouldn't be getting sent to the client
                    anyUnknown = true;
                    continue;
                }

                var locId = "rmc-health-analyzer-reagent-listing";
                // Check critical OD first, since critical OD should always also be over OD amount as well
                if (prototype.CriticalOverdose != null && reagent.Quantity > prototype.CriticalOverdose)
                    locId = "rmc-health-analyzer-reagent-listing.critical-overdose";
                else if (prototype.Overdose != null && reagent.Quantity > prototype.Overdose)
                    locId = "rmc-health-analyzer-reagent-listing.overdose";

                var label = new RichTextLabel();
                label.SetMarkupPermissive(Loc.GetString(locId,
                    ("amount", reagent.Quantity.Float().ToString("F1")),
                    ("reagentColor", prototype.SubstanceColor),
                    ("reagentName", prototype.LocalizedName)));
                window.ChemicalsContainer.AddChild(label);
                anyChemicals = true;
            }
        }

        window.UnknownReagentsLabel.SetMarkupPermissive(Loc.GetString("rmc-health-analyzer-unknown-reagents"));
        window.UnknownChemicalsPanel.Visible = anyUnknown;
        window.ChemicalContentsLabel.Visible = anyChemicals;
        window.ChemicalContentsSeparator.Visible = anyChemicals;
        window.ChemicalsContainer.Visible = anyChemicals;

        window.BloodTypeLabel.Text = uiState.BloodType != null
            ? Loc.GetString("st-scanner-blood-typed", ("type", uiState.BloodType))
            : Loc.GetString("st-scanner-blood");
        var bloodMsg = new FormattedMessage();
        bloodMsg.PushColor(Color.FromHex("#25B732"));

        var percentage = uiState.MaxBlood == 0 ? 100 : uiState.Blood.Float() / uiState.MaxBlood.Float() * 100f;
        var percentageString = MathHelper.CloseTo(percentage, 100) ? "100%" : $"{percentage:F1}%";
        bloodMsg.AddText($"{percentageString}, {uiState.Blood}cl");
        bloodMsg.Pop();
        window.BloodAmountLabel.SetMessage(bloodMsg);

        if (uiState.Bleeding)
            window.Bleeding.SetMarkup(" [bold][color=#DF3E3E]\\[Bleeding\\][/color][/bold]");
        else
            window.Bleeding.SetMessage(string.Empty);

        var temperatureMsg = new FormattedMessage();
        if (uiState.Temperature is { } temperatureKelvin)
        {
            if (uiState.UnpredictedTemperature)
            {
                temperatureMsg.AddText("Measuring...");
            }
            else
            {
                var celsius = TemperatureHelpers.KelvinToCelsius(temperatureKelvin);
                var fahrenheit = TemperatureHelpers.KelvinToFahrenheit(temperatureKelvin);
                temperatureMsg.AddText($"{celsius:F1}ºC ({fahrenheit:F1}ºF)");
            }
        }
        else
        {
            temperatureMsg.AddText("None");
        }

        window.BodyTemperatureLabel.SetMessage(temperatureMsg);

        var pulseMsg = new FormattedMessage();
        pulseMsg.AddText(uiState.Pulse);
        window.PulseLabel.SetMessage(pulseMsg);

        // Stories-NewMed-Start
        UpdateCM13ScannerSections(uiState, window);
        // Stories-NewMed-End

        window.AdviceContainer.RemoveAllChildren();
        // Medication Advice
        if (!isPermaDead)
        {
            window.MedicalAdviceLabel.Visible = true;
            window.MedicalAdviceSeparator.Visible = true;
            MedicalAdvice(target, uiState, window);
            if (window.AdviceContainer.ChildCount == 0)
            {
                window.MedicalAdviceLabel.Visible = false;
                window.MedicalAdviceSeparator.Visible = false;
            }
        }
        else
        {
            window.MedicalAdviceLabel.Visible = false;
            window.MedicalAdviceSeparator.Visible = false;
        }
    }

    // Stories-NewMed-Start
    private static void UpdateCM13ScannerSections(HealthScanState uiState, HealthScannerWindow window)
    {
        window.AlertsBannerContainer.RemoveAllChildren();
        var showPainCrit = uiState.State == MobState.Alive && uiState.InPainCrit;
        if (showPainCrit)
            AddBanner(window.AlertsBannerContainer, Loc.GetString("st-scanner-banner-pain-crit"), "#B02020");
        if (uiState.HeartBroken)
            AddBanner(window.AlertsBannerContainer, Loc.GetString("st-scanner-banner-heart-ruptured"), "#C02020");
        if (uiState.LungRuptured)
            AddBanner(window.AlertsBannerContainer, Loc.GetString("st-scanner-banner-lung-ruptured"), "#C05018");

        if (uiState.State != MobState.Dead && !string.IsNullOrEmpty(uiState.PainLevel))
        {
            window.PainRow.Visible = true;
            var painColor = showPainCrit ? "#FF3333" : uiState.PainLevel switch
            {
                "Numb" => "#5CE1E6",
                "Horrible" or "Severe" => "#FF4444",
                "High" or "Moderate" => "#FFB833",
                "Low" => "#D8D855",
                _ => "#25B732",
            };
            var painText = showPainCrit
                ? Loc.GetString("st-scanner-pain-crit")
                : Loc.GetString($"st-pain-level-{uiState.PainLevel.ToLowerInvariant()}");
            window.PainLabel.SetMarkup($"[color={painColor}][bold]{painText}[/bold][/color]");
        }
        else
        {
            window.PainRow.Visible = false;
        }

        window.LimbsContainer.RemoveAllChildren();
        var hasLimbs = uiState.Limbs != null && uiState.Limbs.Count > 0;
        window.LimbsDamagedLabel.Visible = hasLimbs;
        window.LimbsDamagedSeparator.Visible = hasLimbs;
        window.LimbsContainer.Visible = hasLimbs;

        if (hasLimbs && uiState.Limbs != null)
        {
            var header = new BoxContainer
            {
                Orientation = BoxContainer.LayoutOrientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 2),
            };
            header.AddChild(new Label { Text = Loc.GetString("st-scanner-col-limb"), MinWidth = 95, Modulate = Color.FromHex("#8FA8C8") });
            var bruteHdr = new RichTextLabel { MinWidth = 65 };
            bruteHdr.SetMarkup($"[color=#FF4444][bold]{Loc.GetString("st-scanner-col-brute")}[/bold][/color]");
            header.AddChild(bruteHdr);
            var burnHdr = new RichTextLabel { MinWidth = 65 };
            burnHdr.SetMarkup($"[color=#FFB833][bold]{Loc.GetString("st-scanner-col-burn")}[/bold][/color]");
            header.AddChild(burnHdr);
            header.AddChild(new Label
            {
                Text = Loc.GetString("st-scanner-untreated-hint"),
                HorizontalExpand = true,
                Align = Label.AlignMode.Right,
                Modulate = Color.FromHex("#AAAAAA"),
            });
            window.LimbsContainer.AddChild(header);

            for (var i = 0; i < uiState.Limbs.Count; i++)
            {
                var limb = uiState.Limbs[i];
                var rowBg = new PanelContainer();
                if (i % 2 == 0)
                {
                    rowBg.PanelOverride = new StyleBoxFlat
                    {
                        BackgroundColor = Color.FromHex("#FFFFFF0D"),
                        ContentMarginTopOverride = 2,
                        ContentMarginBottomOverride = 2,
                        ContentMarginLeftOverride = 3,
                        ContentMarginRightOverride = 3,
                    };
                }

                var row = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal };
                row.AddChild(new Label { Text = Loc.GetString($"st-zone-{limb.Name.ToLowerInvariant()}"), MinWidth = 95 });

                if (limb.Missing)
                {
                    var miss = new RichTextLabel();
                    miss.SetMarkup($"[color=#FF3333][bold]{Loc.GetString("st-scanner-missing")}[/bold][/color]");
                    row.AddChild(miss);
                }
                else
                {
                    var bruteText = !limb.Bandaged && limb.Brute > FixedPoint2.Zero && !limb.Robotic
                        ? $"{{{limb.Brute}}}"
                        : $"{limb.Brute}";
                    var bruteColor = limb.Brute > FixedPoint2.Zero ? "#FF4444" : "#FFFFFF";
                    var bruteLbl = new RichTextLabel { MinWidth = 65 };
                    bruteLbl.SetMarkup($"[color={bruteColor}]{bruteText}[/color]");
                    row.AddChild(bruteLbl);

                    var burnText = !limb.Salved && limb.Burn > FixedPoint2.Zero && !limb.Robotic
                        ? $"{{{limb.Burn}}}"
                        : $"{limb.Burn}";
                    var burnColor = limb.Burn > FixedPoint2.Zero ? "#FFB833" : "#FFFFFF";
                    var burnLbl = new RichTextLabel { MinWidth = 65 };
                    burnLbl.SetMarkup($"[color={burnColor}]{burnText}[/color]");
                    row.AddChild(burnLbl);

                    var statusTags = new System.Text.StringBuilder();
                    if (limb.Bleeding) statusTags.Append($"[color=#FF3333][bold]\\[{Loc.GetString("st-scanner-tag-bleeding")}\\][/bold][/color] ");
                    if (limb.InternalBleeding) statusTags.Append($"[color=#FF3333][bold]\\[{Loc.GetString("st-scanner-tag-ib")}\\][/bold][/color] ");
                    if (limb.Broken) statusTags.Append($"[color=#FFFFFF][bold]\\[{Loc.GetString("st-scanner-tag-fractured")}\\][/bold][/color] ");
                    if (limb.Splinted) statusTags.Append($"[color=#33FF33][bold]\\[{Loc.GetString("st-scanner-tag-splinted")}\\][/bold][/color] ");
                    if (limb.ThirdDegreeBurns) statusTags.Append($"[color=#FF3333][bold]\\[{Loc.GetString("st-scanner-tag-third-degree")}\\][/bold][/color] ");
                    if (limb.Eschar) statusTags.Append($"[color=#FF3333][bold]\\[{Loc.GetString("st-scanner-tag-eschar")}\\][/bold][/color] ");
                    if (limb.Robotic)
                    {
                        var cyberTag = Loc.GetString(limb.UncalibratedProsthetic
                            ? "st-scanner-tag-cybernetic-broken"
                            : "st-scanner-tag-cybernetic");
                        statusTags.Append(limb.UncalibratedProsthetic
                            ? $"[color=#FF3333][bold]\\[{cyberTag}\\][/bold][/color] "
                            : $"[color=#33CC33][bold]\\[{cyberTag}\\][/bold][/color] ");
                    }
                    if (limb.OpenIncision) statusTags.Append($"[color=#FF3333][bold]\\[{Loc.GetString("st-scanner-tag-incision")}\\][/bold][/color] ");
                    if (limb.EmbeddedCount > 0) statusTags.Append($"[color=#FFFFFF][bold]\\[{Loc.GetString("st-scanner-tag-embedded", ("count", limb.EmbeddedCount))}\\][/bold][/color] ");

                    if (statusTags.Length > 0)
                    {
                        var tagsLbl = new RichTextLabel { HorizontalExpand = true };
                        tagsLbl.SetMarkup(statusTags.ToString().TrimEnd());
                        row.AddChild(tagsLbl);
                    }
                }

                rowBg.AddChild(row);
                window.LimbsContainer.AddChild(rowBg);
            }
        }

        window.OrgansContainer.RemoveAllChildren();
        var hasOrgans = uiState.Organs != null && uiState.Organs.Count > 0;
        window.OrgansDamagedLabel.Visible = hasOrgans;
        window.OrgansDamagedSeparator.Visible = hasOrgans;
        window.OrgansContainer.Visible = hasOrgans;

        if (hasOrgans && uiState.Organs != null)
        {
            foreach (var organ in uiState.Organs)
            {
                var row = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal };
                row.AddChild(new Label { Text = Loc.GetString($"st-organ-{organ.Name.ToLowerInvariant()}"), MinWidth = 100 });
                var color = organ.Status == "Bruised" ? "#FFB833" : "#FF3333";
                var statusText = Loc.GetString($"st-organ-status-{organ.Status.ToLowerInvariant()}");
                var statusSummary = FormattedMessage.EscapeText(Loc.GetString("st-scanner-organ-status", ("status", statusText), ("damage", $"{organ.Damage:F0}")));
                var lbl = new RichTextLabel();
                var robo = organ.Robotic ? $" [color=#5599FF][bold]{FormattedMessage.EscapeText(Loc.GetString("st-scanner-organ-robotic"))}[/bold][/color]" : "";
                lbl.SetMarkup($"[color={color}][bold]{statusSummary}[/bold][/color]{robo}");
                row.AddChild(lbl);
                window.OrgansContainer.AddChild(row);
            }
        }
    }

    private static void AddBanner(BoxContainer container, string text, string hexColor)
    {
        var panel = new PanelContainer
        {
            Margin = new Thickness(0, 2),
            PanelOverride = new StyleBoxFlat
            {
                BackgroundColor = Color.FromHex(hexColor),
                ContentMarginTopOverride = 3,
                ContentMarginBottomOverride = 3,
                ContentMarginLeftOverride = 6,
                ContentMarginRightOverride = 6,
            },
        };
        var lbl = new RichTextLabel { HorizontalAlignment = Control.HAlignment.Center };
        lbl.SetMarkup($"[bold]{FormattedMessage.EscapeText(text)}[/bold]");
        panel.AddChild(lbl);
        container.AddChild(panel);
    }
    // Stories-NewMed-End

    private void RequestOpenHolocardUi(NetEntity target)
    {
        if (_player.LocalEntity is not null && _entities.GetEntity(target) is { Valid: true })
            _entities.EntityNetManager.SendSystemNetworkMessage(new OpenHolocardFromScanEvent(target));
    }

    private void AddGroup(DamageSpecifier damageSpec, bool hasUntreated, RichTextLabel label, Color color, ProtoId<DamageGroupPrototype> group, string labelStr)
    {
        var msg = new FormattedMessage();
        msg.AddText($"{labelStr}: ");
        msg.PushColor(color);

        var damage = damageSpec.GetDamagePerGroup(_protoManager).GetValueOrDefault(group)
            .Int()
            .ToString(CultureInfo.InvariantCulture);
        msg.AddText(hasUntreated
            ? $"{{{damage}}}"
            : $"{damage}");

        msg.Pop();
        label.SetMessage(msg);
    }

    private void MedicalAdvice(EntityUid target, HealthScanState uiState, HealthScannerWindow window)
    {
        var hasBruteWounds = uiState.HasUntreatedBrute;
        var hasBurnWounds = uiState.HasUntreatedBurn;

        if (_player.LocalEntity is not { } viewer)
            return;

        // Defibrillation related
        if (uiState.State == MobState.Dead)
        {
            if (_mobThresholds.TryGetDeadThreshold(target, out var deadThreshold))
            {
                if (deadThreshold + 30 < uiState.Damage.GetTotal() &&
                    uiState.Chemicals != null &&
                    !uiState.Chemicals.ContainsReagent("CMEpinephrine", null))
                {
                    AddAdvice(Loc.GetString("rmc-health-analyzer-advice-epinephrine"), window);
                }
                else
                {
                    var defib = string.Empty;
                    if (deadThreshold - 20 <= uiState.Damage.GetTotal() && !hasBruteWounds && !hasBurnWounds)
                        defib = Loc.GetString("rmc-health-analyzer-advice-defib-repeated");
                    else if (deadThreshold > uiState.Damage.GetTotal())
                        defib = Loc.GetString("rmc-health-analyzer-advice-defib");

                    if (defib != string.Empty && !_skills.HasAllSkills(viewer, _defibSkill))
                        defib = $"[color=#858585]{defib}[/color]";

                    if (defib != string.Empty)
                        AddAdvice(defib, window);
                }
            }

            AddAdvice(Loc.GetString("rmc-health-analyzer-advice-cpr"), window);
        }

        // Surgery related
        if (_entities.TryGetComponent(target, out HolocardStateComponent? holocardComponent) &&
            holocardComponent.HolocardStatus == HolocardStatus.Xeno)
        {
            var larvaSurgery = Loc.GetString("rmc-health-analyzer-advice-larva-surgery");
            if (!_skills.HasAllSkills(viewer, _larvaSurgerySkill))
                larvaSurgery = $"[color=#858585]{larvaSurgery}[/color]";
            AddAdvice(larvaSurgery, window);
        }

        // TODO RMC14 more surgery advice

        // Wound related
        if (hasBruteWounds)
            AddAdvice(Loc.GetString("rmc-health-analyzer-advice-brute-wounds"), window);

        if (hasBurnWounds)
            AddAdvice(Loc.GetString("rmc-health-analyzer-advice-burn-wounds"), window);

        // Blood related
        if (uiState.Blood < uiState.MaxBlood)
        {
            var bloodPercent = uiState.Blood / uiState.MaxBlood;
            if (bloodPercent < 0.85)
            {
                var bloodPack = Loc.GetString("rmc-health-analyzer-advice-blood-pack");
                if (!_skills.HasAllSkills(viewer, _bloodPackSkill))
                    bloodPack = $"[color=#858585]{bloodPack}[/color]";
                AddAdvice(bloodPack, window);
            }

            if (bloodPercent < 0.9 && uiState.Chemicals != null && !uiState.Chemicals.ContainsReagent("Nutriment", null))
                AddAdvice(Loc.GetString("rmc-health-analyzer-advice-food"), window);
        }

        // TODO RMC14 Pain related medical advice

        // Damage related
        var brute = uiState.Damage.GetDamagePerGroup(_protoManager).GetValueOrDefault(BruteGroup);
        var burn = uiState.Damage.GetDamagePerGroup(_protoManager).GetValueOrDefault(BurnGroup);
        var toxin = uiState.Damage.GetDamagePerGroup(_protoManager).GetValueOrDefault(ToxinGroup);
        var airloss = uiState.Damage.GetDamagePerGroup(_protoManager).GetValueOrDefault(AirlossGroup);
        var genetic = uiState.Damage.GetDamagePerGroup(_protoManager).GetValueOrDefault(GeneticGroup);

        if (airloss > 0 && uiState.State != MobState.Dead)
        {
            if (airloss > 10 && _mob.IsCritical(target))
                AddAdvice(Loc.GetString("rmc-health-analyzer-advice-cpr-crit"), window);

            if (airloss > 30 && uiState.Chemicals != null && !uiState.Chemicals.ContainsReagent("CMDexalin", null))
                AddAdvice(Loc.GetString("rmc-health-analyzer-advice-dexalin"), window);
        }

        if (brute > 30 &&
            uiState.Chemicals != null &&
            !uiState.Chemicals.ContainsReagent("CMBicaridine", null) &&
            uiState.State != MobState.Dead)
        {
            AddAdvice(Loc.GetString("rmc-health-analyzer-advice-bicaridine"), window);
        }

        if (burn > 30 &&
            uiState.Chemicals != null &&
            !uiState.Chemicals.ContainsReagent("CMKelotane", null) &&
            uiState.State != MobState.Dead)
        {
            AddAdvice(Loc.GetString("rmc-health-analyzer-advice-kelotane"), window);
        }

        if (toxin > 10 &&
            uiState.Chemicals != null &&
            !uiState.Chemicals.ContainsReagent("CMDylovene", null) &&
            !uiState.Chemicals.ContainsReagent("Inaprovaline", null) &&
            uiState.State != MobState.Dead)
        {
            AddAdvice(Loc.GetString("rmc-health-analyzer-advice-dylovene"), window);
        }

        // TODO RMC14 Clone damage advice
        // Stories-NewMed-Start
        if (uiState.Limbs != null)
        {
            var needIb = false;
            var needFracture = false;
            var needEschar = false;
            var needThirdDegree = false;
            var needShrapnel = false;
            var needIncision = false;
            var needMissing = false;
            var needCybernetic = false;

            foreach (var limb in uiState.Limbs)
            {
                if (limb.InternalBleeding) needIb = true;
                if (limb.Broken && !limb.Splinted) needFracture = true;
                if (limb.Eschar) needEschar = true;
                if (limb.ThirdDegreeBurns && !limb.Eschar) needThirdDegree = true;
                if (limb.EmbeddedCount > 0) needShrapnel = true;
                if (limb.OpenIncision) needIncision = true;
                if (limb.Missing) needMissing = true;
                if (limb.UncalibratedProsthetic) needCybernetic = true;
            }

            if (needIb) AddAdvice(Loc.GetString("st-scanner-advice-ib"), window);
            if (needFracture) AddAdvice(Loc.GetString("st-scanner-advice-fracture"), window);
            if (needEschar) AddAdvice(Loc.GetString("st-scanner-advice-eschar"), window);
            if (needThirdDegree) AddAdvice(Loc.GetString("st-scanner-advice-third-degree"), window);
            if (needShrapnel) AddAdvice(Loc.GetString("st-scanner-advice-shrapnel"), window);
            if (needIncision) AddAdvice(Loc.GetString("st-scanner-advice-incision"), window);
            if (needMissing) AddAdvice(Loc.GetString("st-scanner-advice-missing"), window);
            if (needCybernetic) AddAdvice(Loc.GetString("st-scanner-advice-cybernetic"), window);
        }

        if (uiState.HeartBroken)
            AddAdvice(Loc.GetString("st-scanner-advice-heart"), window);
        if (uiState.LungRuptured)
            AddAdvice(Loc.GetString("st-scanner-advice-lungs"), window);

        if (uiState.Organs != null && uiState.Organs.Count > 0)
        {
            var hasBrain = false;
            var hasEyes = false;
            foreach (var organ in uiState.Organs)
            {
                if (organ.Name == "Brain") hasBrain = true;
                if (organ.Name == "Eyes") hasEyes = true;
            }

            AddAdvice(Loc.GetString("st-scanner-advice-organs"), window);
            if (hasBrain) AddAdvice(Loc.GetString("st-scanner-advice-brain"), window);
            if (hasEyes) AddAdvice(Loc.GetString("st-scanner-advice-eyes"), window);
        }

        if (uiState.State == MobState.Alive)
        {
            if (uiState.InPainCrit || uiState.PainLevel is "Horrible" or "Severe")
                AddAdvice(Loc.GetString("st-scanner-advice-pain-high"), window);
            else if (uiState.PainLevel is "High" or "Moderate")
                AddAdvice(Loc.GetString("st-scanner-advice-pain-mod"), window);
        }
        // Stories-NewMed-End
    }

    private static void AddAdvice(string text, HealthScannerWindow window)
    {
        var label = new RichTextLabel();
        label.SetMarkupPermissive(text);
        window.AdviceContainer.AddChild(label);
    }
}
