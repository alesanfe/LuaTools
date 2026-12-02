using System.Linq;
using System.Windows;
using System.Windows.Controls;
using LuaTools.Presentation.ViewModels;

namespace LuaTools.Presentation.Views;

public partial class SettingsView : UserControl
{
    private readonly SettingsViewModel _vm;

    public SettingsView(SettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        _vm = viewModel;
        Loaded += (_, _) =>
        {
            _vm.OnViewLoaded();
            if (_vm.PendingSection is { } section)
            {
                _vm.PendingSection = null;
                ScrollToSection(section);
            }
        };
    }

    /// <summary>SET-002: scroll the named section into view. Other pages link here so a
    /// blocked-provider hint or a dashboard status row lands on the exact card to fix.</summary>
    public void ScrollToSection(string? section) => TargetFor(section)?.BringIntoView();

    // "steam" is ambiguous (a Steam row AND a Steam-API row exist): external deep links to the
    // credential card must use "steamapi"; plain "steam" lands on the Steam install card.
    private FrameworkElement? TargetFor(string? section) => section switch
    {
        "account" => Section_Account,
        "hubcap" => Section_Hubcap,
        "ryuu" => Section_Ryuu,
        "install" => Section_Install,
        "general" => Section_General,
        "steam" => Section_Steam,
        "startup" => Section_Startup,
        "sources" => Section_Sources,
        "community" => Section_Community,
        "diagnostics" => Section_Diagnostics,
        "glossary" => Section_Glossary,
        _ => null,
    };

    // SET-002: the index strip under the title scrolls to the picked section.
    private void SectionNav_Click(object sender, RoutedEventArgs e) =>
        TargetFor((sender as FrameworkElement)?.Tag as string)?.BringIntoView();

    // ── SET-005: settings search ─────────────────────────────────────
    // Curated keywords per section tag — the pill's own localized title is matched too.
    // Deliberately no card contents: secrets (typed API keys) must never appear in results.
    private static readonly Dictionary<string, string> SectionKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["account"] = "account sign in login logout session guest perfil cuenta sesión invitado",
        ["hubcap"] = "hubcap api key donation donate clave donación",
        ["ryuu"] = "ryuu api key auth generator clave fuente",
        ["install"] = "install path folder carpeta instalación ruta destino",
        ["general"] = "language idioma theme tema general apariencia colores",
        ["steam"] = "steam path folder reiniciar restart ubicación",
        ["startup"] = "startup arranque inicio auto update actualizar automático",
        ["sources"] = "sources manifest pack json fuentes manifiestos mirror espejo",
        ["community"] = "community discord telegram comunidad soporte help ayuda",
        ["diagnostics"] = "diagnostics logs cache diagnóstico caché registros técnico",
        ["glossary"] = "glossary glosario depot lua plugin loader provider proveedor terms términos",
    };

    private void SettingsSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        string q = (sender as TextBox)?.Text.Trim() ?? "";
        int visible = 0;

        // Pills live inside WrapPanels inside group StackPanels (grouped index).
        // A group collapses entirely when none of its pills match.
        foreach (var group in SectionGroups.Children.OfType<StackPanel>())
        {
            var pills = group.Children.OfType<WrapPanel>().FirstOrDefault();
            int groupVisible = 0;
            if (pills is not null)
            {
                foreach (var pill in pills.Children.OfType<FrameworkElement>())
                {
                    if (pill.Tag is not string tag) continue;

                    bool match = q.Length == 0
                        || (pill is System.Windows.Controls.Primitives.ButtonBase b
                            && b.Content?.ToString()?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                        || (SectionKeywords.TryGetValue(tag, out var kw)
                            && kw.Contains(q, StringComparison.OrdinalIgnoreCase));

                    pill.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
                    if (match) groupVisible++;
                }
            }
            group.Visibility = groupVisible > 0 ? Visibility.Visible : Visibility.Collapsed;
            visible += groupVisible;
        }

        SettingsSearchEmpty.Visibility = q.Length > 0 && visible == 0
            ? Visibility.Visible : Visibility.Collapsed;
    }
}
