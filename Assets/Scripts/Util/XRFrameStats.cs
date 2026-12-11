// =====================================================================
// XRFrameStats.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   HMD（XR のプラグイン）が報告する「フレームの統計」を読むための小さな道具です。
//   頭の動きの計測モードのフレームログに書き、頭の向き r の「飛び」の原因を調べるのに使います。
//
// 【背景（2026-12-11 の調査）】
//   計測したログで、頭の向き r が1フレームだけ 1.5〜2° 飛び、その後の数フレームは止まる（または少し戻る）
//   ことがありました。飛びの 68% は、直前3フレーム以内に「描画が間に合わなかったフレーム（21ms 超）」があり、
//   次のように推定しています。
//     HMD は「画面に表示される予定の時刻」の頭の向きを先読みして返す
//     → フレームが落ちると先読みが一時的に長くなり、r が先に進む → 追いつくと r が止まる
//   これを確かめるため、フレームごとに次の値を記録します。
//
// 【読める値】（プラグインが対応していない値は「無し」になり、ログでは空欄になります）
//   ・RefreshRate      … HMD の画面の更新の速さ [Hz]（例：72）
//   ・DroppedFrames    … 前の更新から落ちたフレームの数
//   ・FramePresentCount… いまのフレームが画面に出された回数（2 以上なら、同じ絵を出し直している）
//   ・AppGpuTime       … アプリの描画に GPU がかかった時間（プラグインが報告するままの値）
//   ・CompositorGpuTime… HMD 側の合成に GPU がかかった時間（同上）
//   ・MotionToPhoton   … 頭が動いてから画面に出るまでの時間（同上）
//
// 【他のファイルとの関係】
//   Modes/HeadMotionMeasurementMode.cs が毎フレーム Read() を呼びます。
//   Unity の XRDisplaySubsystem（XR の画面を受け持つ仕組み）から値を読みます。
// =====================================================================

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace DynamicHighlights
{
    /// <summary>XR のプラグインが報告する、1フレーム分の統計です（無い値は null）。</summary>
    public struct XRFrameSample
    {
        public float? RefreshRate;
        public int? DroppedFrames;
        public int? FramePresentCount;
        public float? AppGpuTime;
        public float? CompositorGpuTime;
        public float? MotionToPhoton;
    }

    /// <summary>XR のプラグインが報告するフレームの統計を読みます。</summary>
    public static class XRFrameStats
    {
        private static readonly List<XRDisplaySubsystem> Displays = new List<XRDisplaySubsystem>();

        /// <summary>動いている XR の画面の仕組みを返します（HMD が無ければ null）。</summary>
        public static XRDisplaySubsystem RunningDisplay()
        {
            SubsystemManager.GetSubsystems(Displays);
            foreach (XRDisplaySubsystem display in Displays)
            {
                if (display.running) return display;
            }
            return null;
        }

        /// <summary>
        /// 画面の更新の速さ [Hz] だけを読みます（GazeDirectionController が毎フレーム表示時刻を組み立てるのに使う）。
        /// ふだんは 72 など。描画が間に合わず更新を3回分待つフレームでは 24（= 72 ÷ 3）のように報告されます。
        /// </summary>
        public static bool TryGetRefreshRate(out float refreshRate)
        {
            refreshRate = 0f;
            XRDisplaySubsystem display = RunningDisplay();
            return display != null && display.TryGetDisplayRefreshRate(out refreshRate);
        }

        /// <summary>いまのフレームの統計を読みます。HMD が無いときは、全部 null の値を返します。</summary>
        public static XRFrameSample Read()
        {
            var sample = new XRFrameSample();
            XRDisplaySubsystem display = RunningDisplay();
            if (display == null) return sample;

            // TryGet○○ は「読めたら true を返し、値を out に入れる」関数。読めなければ null のままにする
            if (display.TryGetDisplayRefreshRate(out float refresh)) sample.RefreshRate = refresh;
            if (display.TryGetDroppedFrameCount(out int dropped)) sample.DroppedFrames = dropped;
            if (display.TryGetFramePresentCount(out int present)) sample.FramePresentCount = present;
            if (display.TryGetAppGPUTimeLastFrame(out float appGpu)) sample.AppGpuTime = appGpu;
            if (display.TryGetCompositorGPUTimeLastFrame(out float compositorGpu)) sample.CompositorGpuTime = compositorGpu;
            if (display.TryGetMotionToPhoton(out float motionToPhoton)) sample.MotionToPhoton = motionToPhoton;
            return sample;
        }
    }
}
