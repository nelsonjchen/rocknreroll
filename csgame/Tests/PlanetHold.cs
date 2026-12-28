using System;
using System.Linq;
using System.Reflection;
using UnityEngine.SceneManagement;

namespace KatamariReroll.Tests;

/// Keeps the planet, which a screen reads ahead as it opens, from being ready until this is disposed: the wait a
/// player has when leaving early, for as long as a contract needs it. Take it before the screen is left.
sealed class PlanetHold : IDisposable
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    readonly object planet;
    readonly bool ready;

    public PlanetHold()
    {
        var source = typeof(SceneManager).GetField("source", Any) is { } field ? field.GetValue(null) : typeof(SceneManager).GetProperty("source", Any).GetValue(null);
        var preparing = (System.Collections.IDictionary)source.GetType().GetField("preparing", Any).GetValue(source);
        planet = preparing.Values.Cast<object>().FirstOrDefault(state => (bool)Field(state, "HomePlanet").GetValue(state)) ?? throw new Exception("the planet is not being prepared");
        ready = (bool)Field(planet, "Ready").GetValue(planet);
        Field(planet, "Ready").SetValue(planet, false);
        Field(planet, "ReadOnly").SetValue(planet, true); // not built further meanwhile
    }

    public void Dispose()
    {
        Field(planet, "ReadOnly").SetValue(planet, false);
        Field(planet, "Ready").SetValue(planet, ready);
    }

    static FieldInfo Field(object of, string name) => of.GetType().GetField(name, Any);
}
