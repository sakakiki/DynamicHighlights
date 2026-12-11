// =====================================================================
// AlphaMeasurementTask.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   「角加速度（α）計測モード」の課題の計算部分です（Unity の画面とは関係ない部分）。
//     ・目標を出す方向の順番を作る（MakeTargetSequence）
//     ・目標を見続けた時間を測り、「見た」と判定する（GazeHold）
//   計算だけなので、EditMode テストで確かめられます。
//
// 【他のファイルとの関係】
//   Modes/AlphaMeasurementMode.cs が、ここを使って課題を進めます。
// =====================================================================

using System;
using System.Collections.Generic;

namespace DynamicHighlights.Core
{
    /// <summary>
    /// 角加速度（α）計測の課題の計算です。
    /// </summary>
    public static class AlphaMeasurementTask
    {
        /// <summary>
        /// 目標を出す方向の順番を作ります。
        /// <para>
        /// angles の中から毎回ランダムに選びます。ただし、ひとつ前の方向（最初は正面 0°）から
        /// minStep 度以上離れたものだけを選ぶので、毎回ある程度の大きさで頭を回すことになります。
        /// seed が同じなら、同じ順番になります（被験者ごとに変えたいときは seed を変える）。
        /// </para>
        /// </summary>
        public static List<float> MakeTargetSequence(int count, IList<float> angles, float minStep, int seed)
        {
            var random = new Random(seed);
            var list = new List<float>(count);
            float previous = 0f;
            var candidates = new List<float>();
            for (int i = 0; i < count; i++)
            {
                candidates.Clear();
                foreach (float a in angles) if (Math.Abs(a - previous) >= minStep) candidates.Add(a);
                if (candidates.Count == 0) candidates.AddRange(angles); // 条件を満たすものが無いときは全部から選ぶ
                float next = candidates[random.Next(candidates.Count)];
                list.Add(next);
                previous = next;
            }
            return list;
        }
    }

    /// <summary>
    /// 目標を「見た」かどうかを判定します。
    /// 目標とのずれが tolerance 度以内の状態が holdSeconds 秒続いたら「見た」とします。
    /// 途中で外れたら、時間は 0 からやり直しです。
    /// </summary>
    public class GazeHold
    {
        /// <summary>続けて目標を見ている時間 [秒]</summary>
        public float HeldTime { get; private set; }

        public void Reset()
        {
            HeldTime = 0f;
        }

        /// <summary>
        /// 1フレーム分進めます。「見た」と判定したら true を返します。
        /// </summary>
        /// <param name="error">目標とのずれ [度]（符号は問わない）</param>
        /// <param name="deltaTime">このフレームの時間 [秒]</param>
        public bool Update(float error, float deltaTime, float tolerance, float holdSeconds)
        {
            if (Math.Abs(error) <= tolerance) HeldTime += deltaTime;
            else HeldTime = 0f;
            return HeldTime >= holdSeconds;
        }
    }
}
