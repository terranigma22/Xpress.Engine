using System.Diagnostics;

namespace Xpress.Engine.Desktop.Telegram;

/// <summary>Si la app que nos lanzó ya no existe (se cerró de golpe), el publicador se cierra: no deja el puerto ocupado.</summary>
public static class ParentWatch
{
    public static void WatchParent(this WebApplication app, int parentId)
    {
        var stopping = app.Lifetime.ApplicationStopping;
        _ = Task.Run(async () =>
        {
            while (!stopping.IsCancellationRequested)
            {
                await Task.Delay(1000);
                if (!IsAlive(parentId)) { app.Lifetime.StopApplication(); return; }
            }
        });
    }

    private static bool IsAlive(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            // Ya no hay ningún proceso con ese id.
            return false;
        }
    }
}
