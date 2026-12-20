using System;
using System.Reflection;

namespace ShaderLoader;

// The game's loading screen, by reflection: its progress bar and its text. Anything that does not fit is left alone.
internal sealed class LoadingScreen
{
    private readonly object _screen;
    private readonly FieldInfo _progress, _stateText;
    private PropertyInfo _text;
    private bool _failed;

    public LoadingScreen(object screen)
    {
        _screen = screen;
        var type = screen.GetType();
        _progress = type.GetField("progress", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        _stateText = type.GetField("stateText", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    }

    public void Show(float progress, string text)
    {
        if (_failed)
            return;
        try
        {
            _progress?.SetValue(_screen, progress);
            object label = _stateText?.GetValue(_screen);
            if (label != null)
            {
                _text = _text ?? label.GetType().GetProperty("text");
                _text?.SetValue(label, text, null);
            }
        }
        catch (Exception e)
        {
            _failed = true;
            Plugin.Log.LogDebug("the loading screen does not take the progress: " + e.Message);
        }
    }
}
