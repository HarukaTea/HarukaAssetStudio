using System.ComponentModel;
using System.Configuration;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace HarukaStudio.Desktop.Properties;

internal static class SettingsMigration
{
    public static void ImportPreviousSettings()
    {
        try
        {
            var current = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal);
            if (File.Exists(current.FilePath)) return;

            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (var application in new[] { "HarukaStudio.Desktop", "HarukaStudio.GUI-Web", "HarukaStudio.GUI" })
            {
                var directory = new DirectoryInfo(Path.Combine(root, application));
                if (!directory.Exists) continue;
                var previous = directory.EnumerateFiles("user.config", SearchOption.AllDirectories)
                    .OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault();
                if (previous == null) continue;

                var userSettings = XDocument.Load(previous.FullName).Root?.Element("userSettings");
                var section = userSettings?.Element("HarukaStudio.Desktop.Properties.Settings") ??
                    userSettings?.Element("HarukaStudio.GUI.Properties.Settings");
                if (section == null) continue;
                var settings = Settings.Default;
                var imported = false;
                foreach (var entry in section.Elements("setting"))
                {
                    var name = (string)entry.Attribute("name");
                    if (name == null || settings.Properties[name] is not { } property || entry.Element("value") is not { } value)
                        continue;
                    try
                    {
                        settings[name] = TypeDescriptor.GetConverter(property.PropertyType).ConvertFromInvariantString(value.Value);
                        imported = true;
                    }
                    catch (Exception ex) when (ex is ArgumentException or FormatException or NotSupportedException or OverflowException)
                    {
                        // Leave a malformed individual preference at its current default.
                    }
                }
                if (imported) { settings.Save(); return; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or ConfigurationErrorsException)
        {
            Logger.Warning("Could not import previous preferences: " + ex.Message);
        }
    }
}
