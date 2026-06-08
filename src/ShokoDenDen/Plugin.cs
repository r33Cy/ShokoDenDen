using Microsoft.Extensions.DependencyInjection;
using Shoko.Plugin.Abstractions;

namespace ShokoDenDen;

public class Plugin : IPlugin
{
    // Shoko will look for this name in the plugin dashboard
    public string Name => "ShokoDenDen";

    // This runs the exact moment Shoko Server boots up and loads your DLL
    public void Load(IServiceCollection services)
    {
        // This is where you will register your custom services,
        // event listeners, or API webhooks into Shoko's main engine.
    }
}