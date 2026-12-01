using LineageClassicHunter.Detection.Configuration;
using OpenCvSharp;

namespace LineageClassicHunter.Detection.Vision;

/// <summary>Loads configured template images once; reports templates that could not be loaded.</summary>
internal sealed class TemplateLibrary : IDisposable
{
    private TemplateLibrary(IReadOnlyList<LoadedTemplate> templates, IReadOnlyList<string> errors)
    {
        Templates = templates;
        Errors = errors;
    }

    public IReadOnlyList<LoadedTemplate> Templates { get; }

    public IReadOnlyList<string> Errors { get; }

    public static TemplateLibrary Load(IEnumerable<DetectionTemplate> definitions, bool grayscale, string baseDirectory)
    {
        var templates = new List<LoadedTemplate>();
        var errors = new List<string>();

        foreach (var definition in definitions)
        {
            var path = Path.IsPathRooted(definition.Path) ? definition.Path : Path.Combine(baseDirectory, definition.Path);
            if (!File.Exists(path))
            {
                errors.Add($"Template '{definition.Label}': file not found ({path}).");
                continue;
            }

            var image = Cv2.ImRead(path, grayscale ? ImreadModes.Grayscale : ImreadModes.Color);
            if (image.Empty())
            {
                image.Dispose();
                errors.Add($"Template '{definition.Label}': not a readable image ({path}).");
                continue;
            }

            templates.Add(new LoadedTemplate(definition.Label, image, definition.Threshold));
        }

        return new TemplateLibrary(templates, errors);
    }

    public void Dispose()
    {
        foreach (var template in Templates)
        {
            template.Dispose();
        }
    }
}
