// =====================================================================
// LookAroundPlan.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   「見回し方3パターンの計測」で、何をどの順番で行うかを決めます。
//   （2026-12-16 の教授のフィードバック：角速度と角加速度を実測して、
//     s の変化への対処を「モデル（s）」と「入力（ω）」のどちらに入れるかを判断する）
//
// 【3つのパターン】
//   ・指定なし … 「まわりを自由に見回してください」
//   ・穏やかに … 「加速と減速を穏やかに、ゆっくり見回してください」
//   ・素早く   … 「素早く見回してください」
//
// 【順番の決め方】
//   指定なしを必ず最初にします（「穏やかに」などの指示を聞いた後だと、自然な動きが変わるため）。
//   残りの2つは、被験者ID の数字が奇数なら 穏やかに → 素早く、偶数なら 素早く → 穏やかに です。
//   同じパターンは続けて行います（例：指定なし、指定なし、穏やかに、穏やかに、素早く、素早く）。
//
// 【他のファイルとの関係】
//   Modes/LookAroundMeasurementMode.cs（計測の進行）と LookAroundAnalysis.cs（集計）が使います。
// =====================================================================

using System.Collections.Generic;

namespace DynamicHighlights.Core
{
    /// <summary>見回し方のパターンです。</summary>
    public enum LookPattern
    {
        Free,   // 指定なし
        Gentle, // 穏やかに
        Fast,   // 素早く
    }

    /// <summary>1回分の計測の予定です。</summary>
    public struct LookTrial
    {
        public LookPattern Pattern; // パターン
        public int Trial;           // そのパターンの何回目か（1 から）
        public int Order;           // 全体の何回目か（1 から）
    }

    /// <summary>見回し方3パターンの計測の、順番と呼び方です。</summary>
    public static class LookAroundPlan
    {
        /// <summary>
        /// パターンの順番を返します。指定なしが最初で、残りの2つは被験者の番号の奇数・偶数で入れ替わります。
        /// swap = true なら、その入れ替えを逆にします（実験者が手で変えるとき）。
        /// </summary>
        public static LookPattern[] PatternOrder(int participantNumber, bool swap)
        {
            bool gentleFirst = participantNumber % 2 != 0; // 奇数なら穏やかにが先
            if (swap) gentleFirst = !gentleFirst;
            return gentleFirst
                ? new[] { LookPattern.Free, LookPattern.Gentle, LookPattern.Fast }
                : new[] { LookPattern.Free, LookPattern.Fast, LookPattern.Gentle };
        }

        /// <summary>全部の計測の予定を、行う順に作ります。</summary>
        public static List<LookTrial> Build(int participantNumber, bool swap, int trialsPerPattern)
        {
            var list = new List<LookTrial>();
            int order = 1;
            foreach (LookPattern pattern in PatternOrder(participantNumber, swap))
            {
                for (int trial = 1; trial <= trialsPerPattern; trial++)
                {
                    list.Add(new LookTrial { Pattern = pattern, Trial = trial, Order = order++ });
                }
            }
            return list;
        }

        /// <summary>CSV やファイル名に使う英語の名前</summary>
        public static string Key(LookPattern pattern)
        {
            switch (pattern)
            {
                case LookPattern.Gentle: return "gentle";
                case LookPattern.Fast: return "fast";
                default: return "free";
            }
        }

        /// <summary>画面に出す日本語の名前</summary>
        public static string Name(LookPattern pattern)
        {
            switch (pattern)
            {
                case LookPattern.Gentle: return "穏やかに";
                case LookPattern.Fast: return "素早く";
                default: return "指定なし";
            }
        }

        /// <summary>被験者に伝える指示の文章</summary>
        public static string Instruction(LookPattern pattern)
        {
            switch (pattern)
            {
                case LookPattern.Gentle: return "加速と減速を穏やかに、ゆっくり見回してください。";
                case LookPattern.Fast: return "素早く見回してください。";
                default: return "まわりを自由に見回してください。";
            }
        }

        /// <summary>英語の名前からパターンに戻します。知らない名前なら false。</summary>
        public static bool TryParseKey(string key, out LookPattern pattern)
        {
            foreach (LookPattern p in new[] { LookPattern.Free, LookPattern.Gentle, LookPattern.Fast })
            {
                if (Key(p) == key)
                {
                    pattern = p;
                    return true;
                }
            }
            pattern = LookPattern.Free;
            return false;
        }
    }
}
