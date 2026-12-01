using LineageClassicHunter.Abstractions.Geometry;

namespace LineageClassicHunter.Abstractions.Automation;

public enum MouseButton
{
    Left = 0,
    Right,
}

/// <summary>Mouse Controller: absolute moves and clicks in physical screen pixels.</summary>
public interface IMouseController
{
    Task MoveToAsync(ScreenPoint point, CancellationToken cancellationToken);

    /// <summary>
    /// Moves to <paramref name="point"/>, presses <paramref name="button"/>, holds it for <paramref name="hold"/> and
    /// releases it. The button is released even if the operation is cancelled.
    /// </summary>
    Task ClickAsync(ScreenPoint point, MouseButton button, TimeSpan hold, CancellationToken cancellationToken);
}

/// <summary>Keyboard Controller: key presses by Win32 virtual-key code.</summary>
public interface IKeyboardController
{
    /// <summary>Presses and releases a key; the key is released even if the operation is cancelled.</summary>
    Task PressKeyAsync(int virtualKey, TimeSpan hold, CancellationToken cancellationToken);
}

/// <summary>
/// Module 9 (Automation Engine): the input abstraction (keyboard + mouse). The Windows implementation uses the
/// documented <c>SendInput</c> API only.
/// </summary>
/// <exception cref="InputBlockedException">Windows refused the input (e.g. the target runs elevated).</exception>
public interface IInputController : IMouseController, IKeyboardController;

/// <summary>Windows refused synthetic input. Reported, never circumvented.</summary>
public sealed class InputBlockedException : Exception
{
    public InputBlockedException()
    {
    }

    public InputBlockedException(string message)
        : base(message)
    {
    }

    public InputBlockedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
