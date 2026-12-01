using System.Globalization;
using LineageClassicHunter.Abstractions.Automation;
using LineageClassicHunter.Abstractions.Geometry;

namespace LineageClassicHunter.Automation.Input;

/// <summary>
/// <see cref="IInputController"/> over the documented <c>SendInput</c> API.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Mouse: absolute moves over the virtual desktop (normalized 0–65535), then button down/up.</item>
/// <item>Keyboard: keys are sent by hardware scan code (what most games read), with the extended flag where needed.</item>
/// <item>A pressed button or key is always released, even when the hold is cancelled.</item>
/// <item>If Windows rejects the input (for example because the target runs elevated) an <see cref="InputBlockedException"/>
/// is thrown; nothing tries to get around it.</item>
/// </list>
/// </remarks>
internal sealed class Win32InputController(IInputSender sender, TimeProvider timeProvider) : IInputController
{
    public Task MoveToAsync(ScreenPoint point, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Send(Move(point));
        return Task.CompletedTask;
    }

    public async Task ClickAsync(ScreenPoint point, MouseButton button, TimeSpan hold, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (down, up) = button == MouseButton.Right
            ? (NativeInput.MouseRightDown, NativeInput.MouseRightUp)
            : (NativeInput.MouseLeftDown, NativeInput.MouseLeftUp);

        Send(Move(point), MouseButtonEvent(down));
        try
        {
            if (hold > TimeSpan.Zero)
            {
                await Task.Delay(hold, timeProvider, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            Send(MouseButtonEvent(up)); // Never leave the button pressed.
        }
    }

    public async Task PressKeyAsync(int virtualKey, TimeSpan hold, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var scanCode = sender.ScanCodeOf(virtualKey);
        var flags = NativeInput.KeyScanCode | (VirtualKeys.IsExtended(virtualKey) ? NativeInput.KeyExtended : 0);

        Send(KeyEvent(virtualKey, scanCode, flags));
        try
        {
            if (hold > TimeSpan.Zero)
            {
                await Task.Delay(hold, timeProvider, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            Send(KeyEvent(virtualKey, scanCode, flags | NativeInput.KeyUp)); // Never leave the key pressed.
        }
    }

    private void Send(params NativeInput.Input[] inputs)
    {
        var (accepted, error) = sender.Send(inputs);
        if (accepted != inputs.Length)
        {
            throw new InputBlockedException(string.Create(
                CultureInfo.InvariantCulture,
                $"Windows accepted {accepted} of {inputs.Length} input event(s) (Win32 error {error}). If the game runs as administrator, run this application as administrator too."));
        }
    }

    private NativeInput.Input Move(ScreenPoint point)
    {
        var desktop = sender.VirtualScreen;
        var x = (int)Math.Round((point.X - desktop.X) * 65535.0 / Math.Max(1, desktop.Width - 1));
        var y = (int)Math.Round((point.Y - desktop.Y) * 65535.0 / Math.Max(1, desktop.Height - 1));
        return new NativeInput.Input
        {
            Type = NativeInput.InputMouse,
            Data = new NativeInput.InputUnion
            {
                Mouse = new NativeInput.MouseInput
                {
                    Dx = Math.Clamp(x, 0, 65535),
                    Dy = Math.Clamp(y, 0, 65535),
                    Flags = NativeInput.MouseMove | NativeInput.MouseAbsolute | NativeInput.MouseVirtualDesk,
                },
            },
        };
    }

    private static NativeInput.Input MouseButtonEvent(uint flags) => new()
    {
        Type = NativeInput.InputMouse,
        Data = new NativeInput.InputUnion { Mouse = new NativeInput.MouseInput { Flags = flags } },
    };

    private static NativeInput.Input KeyEvent(int virtualKey, ushort scanCode, uint flags) => new()
    {
        Type = NativeInput.InputKeyboard,
        Data = new NativeInput.InputUnion
        {
            Keyboard = new NativeInput.KeyboardInput { VirtualKey = (ushort)virtualKey, ScanCode = scanCode, Flags = flags },
        },
    };
}
