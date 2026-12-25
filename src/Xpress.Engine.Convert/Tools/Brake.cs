using Xpress.Engine.Convert.Platforms;

namespace Xpress.Engine.Convert.Tools;

/// <summary>
/// Para un proceso un rato, tal como está, y lo deja seguir. Vale aunque el proceso aún no haya empezado. Lleva la cuenta de lo que trabajó de
/// verdad: lo parado no cuenta.
/// </summary>
internal sealed class Brake(TimeProvider time)
{
    private readonly Lock _sync = new();
    private int? _process;
    private bool _isOn;
    private TimeSpan _worked;
    private long _since = time.GetTimestamp();

    /// <summary>Lo trabajado desde que se creó, sin lo que estuvo parado.</summary>
    public TimeSpan Worked
    {
        get
        {
            lock (_sync)
            {
                return _isOn ? _worked : _worked + time.GetElapsedTime(_since);
            }
        }
    }

    public bool IsOn
    {
        get
        {
            lock (_sync)
            {
                return _isOn;
            }
        }
    }

    public void Set(bool isOn)
    {
        lock (_sync)
        {
            if (_isOn == isOn)
            {
                return;
            }

            if (isOn)
            {
                _worked += time.GetElapsedTime(_since);
            }
            else
            {
                _since = time.GetTimestamp();
            }

            _isOn = isOn;
            Apply();
        }
    }

    /// <summary>El proceso de ahora; null cuando ya acabó.</summary>
    public void Attach(int? process)
    {
        lock (_sync)
        {
            _process = process;
            if (_isOn)
            {
                Apply();
            }
        }
    }

    private void Apply()
    {
        if (_process is { } process)
        {
            ProcessBrake.Set(process, _isOn);
        }
    }
}
