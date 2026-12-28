#if !RECOVERED_ALC
using System;
using System.Reflection;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The caption of the film before the last level goes by the film. A frame that took three seconds counts as a third of
/// one for the game, and the caption stayed on the picture for the rest.
public partial class FilmCaptionContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    sealed class Film : CriMana.IMovieBackend
    {
        public double At = -1;
        public CriMana.Player.Status State = CriMana.Player.Status.Prep;
        public void Load(CriMana.Player player, string path) { }
        public void Start(CriMana.Player player) { }
        public void Stop(CriMana.Player player) { }
        public void Pause(CriMana.Player player, bool paused) { }
        public void SetVolume(CriMana.Player player, float volume) { }
        public long GetTime(CriMana.Player player) => At < 0 ? -1 : (long)(At * 1_000_000);
        public CriMana.Player.Status Poll(CriMana.Player player) => State;
    }

    public override void _Ready()
    {
        int code = 0;
        var (backend, delta) = (CriMana.Player.backend, U.PlayerLoop.deltaTime);
        try
        {
            static T Add<T>() where T : U.Component { var holder = new U.GameObject(typeof(T).Name); holder.SetActive(false); return holder.AddComponent<T>(); }
            static void Set(object owner, string name, object value) => owner.GetType().GetField(name, Any).SetValue(owner, value);
            var work = Add<GlobalWork>();
            typeof(SingletonMonoBehaviour<GlobalWork>).GetField("instance", Any).SetValue(null, work);
            work.localKingText = U.ScriptableObject.CreateInstance<Entity_king_text>();
            work.localKingText.list.Add(new() { TEXT_ID = "caption", TEXT_DATA = new() { "c", "c", "c", "c", "c", "c", "" } });
            typeof(Entity_king_text).GetMethod("OnEnable", Any).Invoke(work.localKingText, null);
            var times = U.ScriptableObject.CreateInstance<Entity_subtitle>();
            times.list.Add(new() { MOVIE_ID = "109", TEXT_ID = "caption", timeStart = 1, timeEnd = 4 });
            var text = new U.GameObject("text"); text.AddComponent<U.UI.Text>(); text.SetActive(false);
            var caption = Add<UISubtitle>();
            Set(caption, "subtitleSetting", times); Set(caption, "objSubtitle", text);
            caption.subTitleID = "109";
            var film = new Film();
            CriMana.Player.backend = film;

            foreach (bool plays in new[] { true, false })
            {
                var player = new CriMana.Player();
                film.State = CriMana.Player.Status.Prep; film.At = -1;
                player.SetFile(null, plays ? "Movies/09.usm" : "Movies/02.usm"); player.Start();
                caption.Init();
                string seen = "";
                void Step(double at, float took) { film.At = at; if (at >= 0) film.State = CriMana.Player.Status.Playing; U.PlayerLoop.deltaTime = took; caption.Draw(); seen += text.activeSelf ? "1" : "0"; }
                if (plays) for (int i = 0; i < 4; i++) Step(-1, .5f); // it loads
                Step(0, .5f); Step(.5, .5f); Step(1.1, .6f); Step(4.1, .3f); Step(4.2, .1f);
                string wanted = plays ? "000000100" : "01111"; // another film: the caption's own time, as it was
                if (seen != wanted) throw new Exception($"{(plays ? "film 09" : "another film")}: the caption was {seen}, not {wanted}");
            }
            GD.Print("film-caption-contract: PASS 2");
        }
        catch (Exception e) { GD.PrintErr("film-caption-contract: FAIL " + e); code = 1; }
        finally { (CriMana.Player.backend, U.PlayerLoop.deltaTime) = (backend, delta); }
        GetTree().Quit(code);
    }
}
#else
namespace KatamariReroll.Tests;
public partial class FilmCaptionContract : Godot.Node { }
#endif
