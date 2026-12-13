using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Microsoft.Xna.Framework;

namespace Engine.Android
{
    /// <summary>
    /// KNI entry activity (keeps the stub's Activity1 name/role). Owns the platform
    /// lifecycle only: hands the AssetManager/files dir to the project-bundle
    /// extractor, hosts the KNI game view, and runs <see cref="AndroidHostGame"/>,
    /// which owns the shared GameBootstrap sequencing.
    /// </summary>
    [Activity(
        Label = "@string/app_name",
        MainLauncher = true,
        Icon = "@drawable/icon",
        AlwaysRetainTaskState = true,
        LaunchMode = LaunchMode.SingleInstance,
        ScreenOrientation = ScreenOrientation.FullUser,
        ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.ScreenSize
    )]
    public class Activity1 : AndroidGameActivity
    {
        private AndroidHostGame? _game;
        private View? _view;

        protected override void OnCreate(Bundle savedInstanceState)
        {
            base.OnCreate(savedInstanceState);

            // MVP project delivery: the bundle lives in APK assets and is extracted
            // to app data on first run. The activity is the only place with an
            // AssetManager, so the environment is handed over before the Game exists.
            AndroidProjectBundle.SetEnvironment(Assets, FilesDir!.AbsolutePath);

            _game = new AndroidHostGame();
            _view = _game.Services.GetService(typeof(View)) as View;

            SetContentView(_view);
            _game.Run();
        }
    }
}
