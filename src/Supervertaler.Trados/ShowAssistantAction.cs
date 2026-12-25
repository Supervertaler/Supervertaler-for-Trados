using System.Windows.Forms;
using Sdl.Desktop.IntegrationApi;
using Sdl.Desktop.IntegrationApi.Extensions;
using Sdl.TranslationStudioAutomation.IntegrationApi;

namespace Supervertaler.Trados
{
    /// <summary>
    /// Keyboard action: Alt+A brings the Supervertaler Assistant pane to the front and puts the
    /// keyboard in it, also when it is behind another pane's tab (Translation Results, which Studio
    /// brings forward by itself at every TM lookup) or auto-hidden. Pressed again while the pane has
    /// the keyboard, it brings back the pane it covered and goes back to the segment.
    ///
    /// <para>No licence check: the pane shows its own notice when there is no licence. No context
    /// menu entry - keyboard only.</para>
    /// </summary>
    [Action("Supervertaler_ShowAssistant", typeof(EditorController),
        Name = "Show Supervertaler Assistant",
        Description = "Bring the Supervertaler Assistant pane to the front; press again to go back to the segment")]
    [Shortcut(Keys.Alt | Keys.A)]
    public class ShowAssistantAction : AbstractAction
    {
        protected override void Execute()
        {
            AiAssistantViewPart.ToggleFocus();
        }
    }
}
