// =====================================================================
// ExperimentModeBase.cs
// ---------------------------------------------------------------------
// 【このファイルの役割】
//   本番の実験とは別の「追加のモード」（頭の動きの計測、影響度候補値の評価）の
//   共通部分をまとめたクラスです。
//
// 【abstract（抽象クラス）とは】
//   そのままでは使わず、これを「継承」した別のクラスで中身を完成させるクラスです。
//   abstract と付いたメソッドは、継承した側で必ず書きます。
//
// 【モードの流れ】
//   実験者パネルの Setup 画面でボタンを押す → Begin() が呼ばれる
//   → モードが動いている間は、実験者パネルにそのモードの画面（DrawPanel）が出る
//   → 「このモードを終了」ボタン → End() で Setup 画面に戻る
//
// 【他のファイルとの関係】
//   ExperimentFlow.cs がモードの開始・終了と画面の切り替えをします。
// =====================================================================

using UnityEngine;

namespace DynamicHighlights
{
    /// <summary>
    /// 追加モードの共通部分です。
    /// </summary>
    public abstract class ExperimentModeBase : MonoBehaviour
    {
        [Tooltip("実験の進行役（設定や、試行の準備の処理を借りる）")]
        public ExperimentFlow flow;

        /// <summary>このモードが動いているか</summary>
        public bool IsActive { get; private set; }

        /// <summary>実験者パネルのボタンに出す名前</summary>
        public abstract string ModeName { get; }

        /// <summary>モードを始めるための条件がそろっていないとき、その理由（無ければ空文字）</summary>
        public virtual string NotReadyReason =>
            flow == null || flow.headDisplay == null || flow.controllerInput == null
                ? "シーンにこのモードの部品がありません。メニュー「DynamicHighlights → 実験シーンを作成」で作り直してください。"
                : "";

        /// <summary>モードを開始します。継承した側は最初に base.Begin() を呼びます。</summary>
        public virtual void Begin()
        {
            IsActive = true;
            flow.ResetScene();             // 制御なし、オブジェクトは隠す
            flow.instructionPanel.Hide();  // 正面の説明パネルは隠し、視界に固定した表示を使う
        }

        /// <summary>モードを終了して Setup 画面に戻します。継承した側は最後に base.End() を呼びます。</summary>
        public virtual void End()
        {
            IsActive = false;
            flow.logger.RecordingEnabled = true; // 体験だけで始めた場合も、次は記録する状態に戻す
            flow.headDisplay.Hide();
            flow.ResetScene();
            flow.ShowPreparingMessage();
        }

        /// <summary>実験者パネルの中身を描きます（OnGUI の中で呼ばれる）。</summary>
        public abstract void DrawPanel();
    }
}
