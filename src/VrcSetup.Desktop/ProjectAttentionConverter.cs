using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using VrcSetup.Core;

namespace VrcSetup_Desktop;

public sealed class ProjectAttentionConverter : IValueConverter
{
    public static string Description(ProjectSnapshot project)
    {
        if (project.CreatorCompanionUnknown && !project.Incomplete && project.MissingPackages.Length == 0)
            return UiText.Text("Your project is ready. Check whether it appears in Creator Companion; if needed, add it there as an existing project. You do not need to import it again.");
        if (project.CreatorCompanionPending && !project.Incomplete && project.MissingPackages.Length == 0)
            return UiText.Text("Your project is ready. It was not added to Creator Companion. Retry here, or add it there as an existing project. You do not need to import it again.");
        var message = UiText.Text(project.IncompleteStep == "vpm" ? "The last package change did not finish. Your project was kept. Review its packages before continuing." : project.Incomplete ? "An operation on this project did not finish. Your project was kept. Review the project before continuing." : "This project needs attention. Review its packages before continuing.");
        if (project.MissingPackages.Length > 0)
            message += "\n" + string.Format(UiText.Text(project.PackageRetrySafe ? "Not installed: {0}. Try again to restore the missing packages." : "Packages not found: {0}"), string.Join(", ", project.MissingPackages.Select(VrcSetup.Infrastructure.PackageCatalog.FriendlyName)));
        if (project.MissingPackages.Contains("com.poiyomi.pro", StringComparer.OrdinalIgnoreCase))
            message += "\n" + UiText.Text("Poiyomi Pro also needs Patreon sign-in in Unity to download the shader.");
        return message;
    }
    internal static bool NeedsAttention(ProjectSnapshot project) =>
        project.CreatorCompanionPending || project.CreatorCompanionUnknown || project.Incomplete
        || project.Status != "Ready" || project.MissingPackages.Length > 0;

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is not ProjectSnapshot project) return Visibility.Collapsed;
        if (parameter?.ToString() == "Label") return project.Incomplete ? "Setup unfinished" : project.Status;
        return NeedsAttention(project) ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}
