using Android.App;
using Android.Content;
using Android.Runtime;

namespace ACS_View.Platforms.Android
{
    [Application]
    public class MainApplication : MauiApplication
    {
        public MainApplication(IntPtr handle, JniHandleOwnership ownership)
            : base(handle, ownership)
        {
        }

        private static long lastTrim;
        internal static bool CanPreloadHealthModules
        {
            get
            {
                var signal = Interlocked.Read(ref lastTrim);
                if (signal != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(signal) < TimeSpan.FromMinutes(1))
                    return false;

                using var activityManager = global::Android.App.Application.Context.GetSystemService(ActivityService) as ActivityManager;
                return activityManager?.IsLowRamDevice == false;
            }
        }

        public override void OnTrimMemory(TrimMemory level)
        {
            base.OnTrimMemory(level);
            Interlocked.Exchange(ref lastTrim, System.Diagnostics.Stopwatch.GetTimestamp());
            ACS_View.Infrastructure.Services.MemoryDiagnostics.Capture($"android/trim/{(int)level}");
        }

        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }
}
