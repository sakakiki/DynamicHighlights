// =====================================================================
// CandidateEvaluationMode.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   「影響度候補値評価モード」です。動的制御の「角速度の影響度 k」の候補を、本番と同じ鑑賞で見比べて
//   10点満点で採点してもらい、本番で使う k を絞り込むために使います。
//
// 【流れ】
//   評価する式（直線型 / 反比例型 / 2次型）は、開始時の設定（dynamicModel）で決まり、候補もその式の一覧を使います。
//   同じ流れで式の型を比べる ModelComparisonMode は、このクラスを継承して「候補の作り方」などを差し替えています。
//
//   ① 基準 … 制御なしで6試行（3パターン × 左右1回）。「これを 5 点とします」と伝える。採点はしない。
//   ② 候補 … 候補の k を、1周の中で重ならないようにシャッフルした順番で、動的制御で6試行ずつ。
//   ③ 採点 … 6試行が終わるたびに、視界の中の画面で「見やすさ」を 0〜10 点で採点する。
//              スティックの左右（キーボードは ← →）で点数を変え、トリガー（Enter / T）で決定する。
//   ④ 候補の一覧を、設定の回数（candidateRounds）だけ繰り返す。
//
//   試行の開始と終了は、本番と同じく実験者の Space キーです。
//
// 【保存するデータ】
//   ExperimentData/Candidate_評価者ID_日時.csv       … 採点（生データ。1行 = 1回の採点）
//   ExperimentData/CandidateEval_…_frames.csv       … 各試行のフレームログ（本番と同じ形）
//   集計と棒グラフは、メニュー「DynamicHighlights → 候補値評価を集計」で行います。
//
// 【他のファイルとの関係】
//   CandidateEvaluationPlan（順番と試行）、ExperimentFlow（試行の準備・注視の計測）、
//   ExperimentLogger（フレームログ）、ControllerInput（採点の操作）、CandidateScores（集計）を使います。
// =====================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DynamicHighlights.Core;
using UnityEngine;
using UnityEngine.InputSystem;

namespace DynamicHighlights
{
    /// <summary>
    /// 影響度の候補を採点するモードです。
    /// </summary>
    public class CandidateEvaluationMode : ExperimentModeBase
    {
        /// <summary>モードの中の状態</summary>
        public enum Phase
        {
            Waiting,  // 次の試行の開始待ち
            Running,  // 試行中
            Scoring,  // 採点中
            Finished, // すべて終了
        }

        /// <summary>6試行のまとまり1つ分（基準または候補）</summary>
        private class EvaluationSet
        {
            public bool IsBaseline;
            public CandidateItem Item;       // 候補の情報（基準では使わない）
            public List<PlannedTrial> Trials;
        }

        private const int BaselineScore = 5;  // 基準（制御なし）の点数
        private const int MaxScore = 10;
        private const float ConfirmDelay = 0.5f; // 採点の画面が出てすぐの押し間違いを防ぐ時間 [秒]

        public override string ModeName => "影響度候補値評価";

        /// <summary>いまの状態</summary>
        public Phase CurrentPhase { get; private set; } = Phase.Finished;

        /// <summary>採点を書き込んでいる CSV ファイル</summary>
        public string ScoreFilePath { get; private set; } = "";

        private List<EvaluationSet> _sets = new List<EvaluationSet>();
        private int _setIndex;
        private int _trialIndex;
        private float _trialTime;
        private int _score;
        private float _scoringStartTime;
        private string _setStartedAt = "";
        private string _evaluatorId = "";
        private WidthReference _width; // この回の「幅の固定のしかた」（開始時の設定）
        private readonly List<ScoreEntry> _scores = new List<ScoreEntry>(); // この回の採点

        private EvaluationSet CurrentSet => _sets[_setIndex];
        private PlannedTrial CurrentTrial => CurrentSet.Trials[_trialIndex];

        public override string NotReadyReason
        {
            get
            {
                string reason = base.NotReadyReason;
                if (reason != "") return reason;
                return flow.config.IsValid(out string message) ? "" : $"設定に問題があります：{message}";
            }
        }

        // =================================================================
        // 継承した側（式の型の比較モード）で差し替えるところ
        // virtual は「継承したクラスで中身を置き換えてもよい」という印です。
        // =================================================================

        /// <summary>採点ファイル名の先頭</summary>
        protected virtual string ScoreFilePrefix => "Candidate_";

        /// <summary>フレームログのファイル名の先頭</summary>
        protected virtual string FrameLogPrefix => "CandidateEval_";

        /// <summary>評価する候補を、評価する順番に作ります。</summary>
        protected virtual List<CandidateItem> BuildItems(string evaluatorId, ExperimentConfig config)
        {
            return CandidateEvaluationPlan.BuildOrder(
                evaluatorId, config.ActiveCandidateInfluences, config.candidateRounds, config.dynamicModel);
        }

        /// <summary>実験者パネルに出す、このモードの設定の説明</summary>
        protected virtual string DescribeSettings(ExperimentConfig config)
        {
            return $"式：{ExperimentPlan.DescribeModel(config.dynamicModel)}";
        }

        /// <summary>実験者パネルに出す、候補の名前（被験者の画面には出しません）</summary>
        protected virtual string DescribeCandidate(DynamicModel model, float influence)
        {
            return $"k = {influence:0.###}";
        }

        // =================================================================
        // 開始・終了
        // =================================================================

        public override void Begin()
        {
            base.Begin();

            ExperimentConfig config = flow.config;
            _evaluatorId = flow.participantId;
            _width = config.widthReference;
            _scores.Clear();

            // ① 順番を作る（最初に基準、その後に候補）
            var random = new System.Random(ExperimentPlan.StableHash(_evaluatorId) * 17);
            _sets = new List<EvaluationSet>
            {
                new EvaluationSet
                {
                    IsBaseline = true,
                    Trials = CandidateEvaluationPlan.BuildTrials(config, 0,
                        new ConditionSpec(ViewingCondition.NoControl), random),
                },
            };
            foreach (CandidateItem item in BuildItems(_evaluatorId, config))
            {
                List<PlannedTrial> trials = CandidateEvaluationPlan.BuildTrials(config, item.Order,
                    new ConditionSpec(ViewingCondition.DynamicControl, item.Influence), random);
                foreach (PlannedTrial trial in trials) trial.Model = item.Model; // この候補の式で制御する
                _sets.Add(new EvaluationSet { Item = item, Trials = trials });
            }

            // ② 採点の CSV を新しく作る
            Directory.CreateDirectory(flow.logger.OutputDirectory);
            string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            ScoreFilePath = Path.Combine(flow.logger.OutputDirectory,
                $"{ScoreFilePrefix}{SanitizeId(_evaluatorId)}_{timestamp}.csv");
            File.WriteAllText(ScoreFilePath, CandidateScores.Header + "\n", new UTF8Encoding(true));

            _setIndex = 0;
            _trialIndex = 0;
            EnterWaiting("");
        }

        public override void End()
        {
            flow.logger.EndFrameLogOnly();
            CurrentPhase = Phase.Finished;
            base.End();
        }

        // =================================================================
        // 毎フレームの処理
        // =================================================================

        private void Update()
        {
            if (!IsActive) return;
            Keyboard keyboard = Keyboard.current;

            switch (CurrentPhase)
            {
                case Phase.Waiting:
                    if (keyboard != null && keyboard.spaceKey.wasPressedThisFrame) StartTrial();
                    break;
                case Phase.Running:
                    if (keyboard != null && keyboard.spaceKey.wasPressedThisFrame) EndTrial();
                    break;
                case Phase.Scoring:
                    UpdateScoring();
                    break;
            }
        }

        private void LateUpdate()
        {
            if (!IsActive || CurrentPhase != Phase.Running) return;

            _trialTime += Time.deltaTime;
            string gazed = flow.MeasureGaze(_trialTime);
            flow.logger.LogFrame(_trialTime, gazed);

            if (flow.config.trialDurationSeconds > 0f && _trialTime >= flow.config.trialDurationSeconds)
            {
                EndTrial();
            }
        }

        // =================================================================
        // 試行
        // =================================================================

        /// <summary>次の試行の開始を待つ状態にします。</summary>
        /// <param name="header">説明の前に付ける文章</param>
        private void EnterWaiting(string header)
        {
            CurrentPhase = Phase.Waiting;
            flow.ResetScene();
            flow.headDisplay.Hide();

            string title = CurrentSet.IsBaseline
                ? $"【基準の鑑賞】この見え方を {BaselineScore} 点とします"
                : $"【評価 {CurrentSet.Item.Order} / {_sets.Count - 1}】";

            flow.instructionPanel.Show(
                header +
                $"{title}\n試行 {_trialIndex + 1} / {CurrentSet.Trials.Count}\n" +
                ExperimentFlow.DescribeInstruction(CurrentTrial) +
                "\nこの表示が正面に見えるように体と顔を向けて、\n準備ができたら実験者に合図してください。");
        }

        /// <summary>試行を始めます（テストからも呼べるよう public にしています）。</summary>
        public void StartTrial()
        {
            if (!IsActive || CurrentPhase != Phase.Waiting) return;
            if (_trialIndex == 0)
            {
                _setStartedAt = Now();
            }

            flow.PrepareTrialScene(CurrentTrial);
            flow.logger.BeginTrial(_evaluatorId, CurrentTrial, FrameLogPrefix);
            flow.instructionPanel.Hide();
            _trialTime = 0f;
            CurrentPhase = Phase.Running;
        }

        /// <summary>試行を終えます（テストからも呼べるよう public にしています）。</summary>
        public void EndTrial()
        {
            if (!IsActive || CurrentPhase != Phase.Running) return;
            flow.logger.EndFrameLogOnly();

            _trialIndex++;
            if (_trialIndex < CurrentSet.Trials.Count)
            {
                EnterWaiting("");
                return;
            }

            if (CurrentSet.IsBaseline)
            {
                // 基準は採点せず、5点として記録して次へ
                AppendScoreRow("0", "0", CandidateScores.BaselineLabel, BaselineScore, ""); // 基準に式は無い
                NextSet($"基準の鑑賞は終わりです。\nいまの見え方を {BaselineScore} 点とします。\n\n");
            }
            else
            {
                EnterScoring();
            }
        }

        // =================================================================
        // 採点
        // =================================================================

        private void EnterScoring()
        {
            CurrentPhase = Phase.Scoring;
            flow.ResetScene();
            flow.instructionPanel.Hide();
            _score = BaselineScore;
            _scoringStartTime = Time.unscaledTime;
            ShowScore();
        }

        private void ShowScore()
        {
            // 点数の目盛り（選んでいる点数を［］で囲む）
            string scale = string.Join(" ", Enumerable.Range(0, MaxScore + 1)
                .Select(i => i == _score ? $"[{i}]" : $" {i} "));

            flow.headDisplay.Show(
                "【採点】いまの見え方の「見やすさ」は何点ですか？\n" +
                $"（制御なしの見え方が {BaselineScore} 点）\n\n" +
                $"{_score} 点\n{scale}\n\n" +
                "スティック左右で選んで、トリガーで決定");
        }

        private void UpdateScoring()
        {
            ControllerInput input = flow.controllerInput;
            if (input.StickStep != 0)
            {
                SetScore(_score + input.StickStep);
            }
            if (input.ConfirmPressedThisFrame && Time.unscaledTime - _scoringStartTime >= ConfirmDelay)
            {
                ConfirmScore();
            }
        }

        /// <summary>点数を変えます（0〜10 に収めます）。</summary>
        public void SetScore(int value)
        {
            if (CurrentPhase != Phase.Scoring) return;
            _score = Mathf.Clamp(value, 0, MaxScore);
            ShowScore();
        }

        /// <summary>いまの点数で決定して、保存します。</summary>
        public void ConfirmScore()
        {
            if (CurrentPhase != Phase.Scoring) return;

            CandidateItem item = CurrentSet.Item;
            AppendScoreRow(item.Round.ToString(CultureInfo.InvariantCulture),
                item.Order.ToString(CultureInfo.InvariantCulture),
                item.Influence.ToString("0.###", CultureInfo.InvariantCulture),
                _score, item.Model.ToString());
            _scores.Add(new ScoreEntry(item.Model, item.Influence, _score, _width));

            flow.headDisplay.Hide();
            NextSet("採点を記録しました。\n\n");
        }

        /// <summary>次のまとまりに進みます。全部終わったら終了の表示にします。</summary>
        private void NextSet(string header)
        {
            _setIndex++;
            _trialIndex = 0;
            if (_setIndex < _sets.Count)
            {
                EnterWaiting(header);
                return;
            }

            CurrentPhase = Phase.Finished;
            flow.ResetScene();
            flow.instructionPanel.Show("すべての評価が終了しました。\nご協力ありがとうございました。\n\nHMD を外してください。");
        }

        // =================================================================
        // 保存
        // =================================================================

        private void AppendScoreRow(string round, string order, string influence, int score, string model)
        {
            string line = string.Join(",", SanitizeId(_evaluatorId), round, order, influence,
                score.ToString(CultureInfo.InvariantCulture), _setStartedAt, Now(), model, _width.ToString());
            File.AppendAllText(ScoreFilePath, line + "\n", new UTF8Encoding(false));
        }

        private static string Now()
        {
            return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        /// <summary>CSV やファイル名で困る文字（カンマや \ / : など）を「_」にします。</summary>
        private static string SanitizeId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return "Unknown";
            foreach (char c in Path.GetInvalidFileNameChars().Concat(new[] { ',' })) id = id.Replace(c, '_');
            return id.Trim();
        }

        // =================================================================
        // 実験者パネル
        // =================================================================

        public override void DrawPanel()
        {
            var small = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true };
            GUILayout.Label($"{ModeName}モード　評価者：{_evaluatorId}　{DescribeSettings(flow.config)}　" +
                            ExperimentPlan.DescribeWidthReference(_width));

            if (CurrentPhase == Phase.Finished)
            {
                GUILayout.Label("すべての評価が終了しました。");
            }
            else
            {
                string set = CurrentSet.IsBaseline
                    ? "基準（制御なし）"
                    : $"{CurrentSet.Item.Order} / {_sets.Count - 1}（{CurrentSet.Item.Round} 周目）　" +
                      DescribeCandidate(CurrentSet.Item.Model, CurrentSet.Item.Influence);
                GUILayout.Label($"いまの評価：{set}");

                switch (CurrentPhase)
                {
                    case Phase.Waiting:
                        GUILayout.Label($"試行 {_trialIndex + 1}/{CurrentSet.Trials.Count}　" +
                                        $"{ExperimentPlan.DescribePattern(CurrentTrial.Pattern)}　{ExperimentPlan.DescribeSide(CurrentTrial.Side)}");
                        GUILayout.Label("状態：待機中（被験者が正面を向いたら Space で開始）");
                        break;
                    case Phase.Running:
                        GUILayout.Label($"試行 {_trialIndex + 1}/{CurrentSet.Trials.Count}　{_trialTime:F1} 秒（Space で終了）");
                        break;
                    case Phase.Scoring:
                        GUILayout.Label($"状態：採点中　{_score} 点（被験者がスティックとトリガーで入力。キーボードは ←→ と Enter）");
                        break;
                }
            }

            // いまの回の候補ごとの平均
            List<ScoreSummary> summaries = CandidateScores.Summarize(_scores);
            if (summaries.Count > 0)
            {
                GUILayout.Space(6);
                GUILayout.Label("この回の候補ごとの平均（回数）：", small);
                foreach (ScoreSummary s in summaries)
                {
                    GUILayout.Label($"　{DescribeCandidate(s.Model, s.Influence)}：{s.Mean:F1} 点（{s.Count} 回）", small);
                }
            }
            GUILayout.Label($"保存先：{ScoreFilePath}", small);
        }
    }
}
