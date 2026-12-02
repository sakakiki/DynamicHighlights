// =====================================================================
// StandardOmegaMeasurementMode.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   「標準角速度測定モード」です。動的制御の標準角速度 ω_std を決めるために使います。
//
// 【できること】
//   ・VR の視界の正面に、本研究の角速度の計算（直近 N フレームの単純平均）で求めた |ω| を出し続ける
//   ・コントローラーのトリガーを引いている間の |ω| を、時間で重みを付けて平均する
//       引いている間 … 経過時間と途中の平均を表示
//       離したら     … 結果を残して表示
//       次に引いたら … 新しい測定を始める
//   ・過去の測定結果（平均・時間）の一覧を表示する（保存はしない。Play を止めると消える）
//
// 【使い方の例】
//   ふつうに景色を見回してもらいながらトリガーを引き、10 秒ほどの平均を数回測って、
//   その平均を ExperimentConfig の Standard Omega に入力します。
//
// 【他のファイルとの関係】
//   GazeDirectionController（ω を読む）、ControllerInput（トリガー）、
//   視界に固定した表示（InstructionPanel をカメラの子に置いたもの）を使います。
//   HMD が無いときは、←→（Shift で速く）で頭を回し、T キーをトリガーの代わりにできます。
// =====================================================================

using System.Collections.Generic;
using System.Linq;
using DynamicHighlights.Core;
using UnityEngine;

namespace DynamicHighlights
{
    /// <summary>
    /// 標準角速度を測定するモードです。
    /// </summary>
    public class StandardOmegaMeasurementMode : ExperimentModeBase
    {
        /// <summary>1回分の測定結果</summary>
        public struct Result
        {
            public float Average;  // 平均の |ω| [度/秒]
            public float Duration; // 測った時間 [秒]
        }

        private readonly List<Result> _results = new List<Result>(); // 過去の測定結果（実行中だけ保持）
        private readonly TimeWeightedAverage _current = new TimeWeightedAverage();
        private bool _measuring;

        public override string ModeName => "標準角速度測定";

        /// <summary>過去の測定結果</summary>
        public IReadOnlyList<Result> Results => _results;

        public override void Begin()
        {
            base.Begin();
            _measuring = false;
            _current.Reset();
            flow.controller.Recenter();
        }

        public override void End()
        {
            _measuring = false;
            base.End();
        }

        // GazeDirectionController（実行順 -100）の LateUpdate の後に呼ばれるので、このフレームの ω を読める
        private void LateUpdate()
        {
            if (!IsActive) return;

            float omega = Mathf.Abs(flow.controller.Omega);
            bool held = flow.controllerInput.TriggerHeld;

            if (held && !_measuring)
            {
                // 引き始め：新しい測定を始める
                _current.Reset();
                _measuring = true;
            }

            if (held)
            {
                _current.Add(omega, Time.deltaTime);
            }
            else if (_measuring)
            {
                // 離した：結果を残す
                _measuring = false;
                if (_current.Duration > 0f)
                {
                    _results.Add(new Result { Average = _current.Average, Duration = _current.Duration });
                }
            }

            flow.headDisplay.Show(BuildDisplayText(omega));
        }

        /// <summary>VR の視界に出す文章を作ります。</summary>
        private string BuildDisplayText(float omega)
        {
            string status;
            if (_measuring)
            {
                status = $"測定中　{_current.Duration:F1} 秒\n平均　{_current.Average:F1} °/秒";
            }
            else if (_results.Count > 0)
            {
                Result last = _results[_results.Count - 1];
                status = $"直近の結果　平均 {last.Average:F1} °/秒（{last.Duration:F1} 秒）\n" +
                         "もう一度測るにはトリガーを引いてください";
            }
            else
            {
                status = "トリガーを引いている間、平均を測ります";
            }

            return $"【標準角速度の測定】\n\nいまの角速度　{omega:F0} °/秒\n\n{status}";
        }

        public override void DrawPanel()
        {
            GUILayout.Label("標準角速度測定モード");
            GUILayout.Label($"いまの |ω| = {Mathf.Abs(flow.controller.Omega):F1} °/秒" +
                            (_measuring ? $"　測定中 {_current.Duration:F1} 秒　平均 {_current.Average:F1}" : ""));
            GUILayout.Label("トリガー（キーボードは T）を引いている間の平均を測ります。");

            if (_results.Count == 0)
            {
                GUILayout.Label("まだ結果はありません。");
            }
            else
            {
                var small = new GUIStyle(GUI.skin.label) { fontSize = 14 };
                int from = Mathf.Max(0, _results.Count - 12);
                for (int i = from; i < _results.Count; i++)
                {
                    GUILayout.Label($"　{i + 1}回目：平均 {_results[i].Average:F1} °/秒（{_results[i].Duration:F1} 秒）", small);
                }
                GUILayout.Label($"全 {_results.Count} 回の平均の平均：{_results.Average(r => r.Average):F1} °/秒");
                GUILayout.Label($"設定の標準角速度：{flow.config.OmegaStd:F1} °/秒（ExperimentConfig の Standard Omega）", small);
                if (GUILayout.Button("結果を消す")) _results.Clear();
            }
        }
    }
}
