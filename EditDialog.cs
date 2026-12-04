// ============================================================================
//  EditDialog.cs —— 编辑单个项目（名称 / 别名 / 分组 / 图标 / 收藏）
//  自定义项目还可以改目标；扫描来的 .lnk 目标由快捷方式本身决定，这里不改。
//  删除启动器引用永远不会删除原始文件。
// ============================================================================

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace QuickLaunch
{
    internal sealed class EditDialog : Form
    {
        private readonly AppItem _it;
        private readonly Config _cfg;

        private PInput _name, _alias, _group, _icon, _target;
        private PCheck _fav;
        private Label _error;

        public bool Saved;

        public EditDialog(AppItem item, Config cfg)
        {
            _it = item;
            _cfg = cfg;

            Text = "编辑项目";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Tok.P.Surface;
            Font = Tok.FBody;
            KeyPreview = true;
            int dlgW = Tok.Px(420);
            int pad = Tok.Px(24);
            int y = Tok.Px(20);
            int w = dlgW - pad * 2;

            Label head = new Label();
            head.Text = "编辑项目";
            head.Font = Tok.FHeadingM;
            head.ForeColor = Tok.P.TextPrimary;
            head.AutoSize = true;
            head.Location = new Point(pad, y);
            Controls.Add(head);
            y += Tok.Px(34);

            Label bind = new Label();
            bind.Text = _it.IsCustom ? "用户添加 · " + KindText(_it.Kind) : "来自 " + Path.GetFileName(_it.LinkPath);
            bind.Font = Tok.FCaption;
            bind.ForeColor = Tok.P.TextMuted;
            bind.AutoSize = true;
            bind.Location = new Point(pad, y);
            Controls.Add(bind);
            y += Tok.Px(26);

            if (_it.IsCustom)
            {
                y = AddField("目标", _it.Target, y, pad, w, out _target);
            }

            y = AddField("显示名称", _it.Name, y, pad, w, out _name);
            y = AddField("别名（逗号分隔）", _it.CustomAlias, y, pad, w, out _alias);
            y = AddField("分组", _it.Group, y, pad, w, out _group);

            // 图标：一行输入 + 浏览
            Label li = FieldLabel("自定义图标（.ico / .exe，可留空）", pad, y);
            Controls.Add(li);
            y += Tok.Px(20);
            _icon = new PInput();
            _icon.Backdrop = Tok.P.Surface;
            _icon.Value = _it.CustomIcon;
            _icon.SetBounds(pad, y, w - Tok.Px(80), Tok.Px(42));
            Controls.Add(_icon);

            PButton browse = new PButton("浏览…", BtnKind.Secondary);
            browse.Backdrop = Tok.P.Surface;
            browse.Compact = true;
            browse.ApplyTheme();
            browse.SetBounds(pad + w - Tok.Px(72), y + Tok.Px(5), Tok.Px(72), Tok.Px(30));
            browse.Click += delegate
            {
                using (OpenFileDialog d = new OpenFileDialog())
                {
                    d.Filter = "图标或程序|*.ico;*.exe;*.dll|所有文件|*.*";
                    if (d.ShowDialog(this) == DialogResult.OK) _icon.Value = d.FileName;
                }
            };
            Controls.Add(browse);
            y += Tok.Px(50);

            _fav = new PCheck();
            _fav.Text = "收藏（置顶显示）";
            _fav.Backdrop = Tok.P.Surface;
            _fav.SetCheckedSilent(_it.Fav);
            _fav.SetBounds(pad, y, w, Tok.Px(28));
            Controls.Add(_fav);
            y += Tok.Px(36);

            _error = new Label();
            _error.ForeColor = Tok.P.Danger;
            _error.Font = Tok.FCaption;
            _error.AutoSize = false;
            _error.SetBounds(pad, y, w, Tok.Px(20));
            Controls.Add(_error);
            y += Tok.Px(26);

            int by = y;
            ClientSize = new Size(dlgW, by + Tok.Px(54));

            PButton cancel = new PButton("取消", BtnKind.Secondary);
            cancel.Backdrop = Tok.P.Surface;
            cancel.ApplyTheme();
            cancel.SetBounds(dlgW - pad - Tok.Px(88) - Tok.Px(8) - Tok.Px(88), by, Tok.Px(88), Tok.Px(32));
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(cancel);

            PButton ok = new PButton("保存", BtnKind.Primary);
            ok.Backdrop = Tok.P.Surface;
            ok.ApplyTheme();
            ok.SetBounds(dlgW - pad - Tok.Px(88), by, Tok.Px(88), Tok.Px(32));
            ok.Click += delegate { Save(); };
            Controls.Add(ok);

            AcceptButton = null;
            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); e.Handled = true; }
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Glass.Apply(Handle, Tok.P.IsDark);
        }

        private static string KindText(string kind)
        {
            if (kind == "url") return "网址";
            if (kind == "folder") return "文件夹";
            return "文件";
        }

        private Label FieldLabel(string text, int x, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = Tok.FCaption;
            l.ForeColor = Tok.P.TextMuted;
            l.AutoSize = true;
            l.Location = new Point(x, y);
            return l;
        }

        private int AddField(string label, string value, int y, int pad, int w, out PInput box)
        {
            Controls.Add(FieldLabel(label, pad, y));
            y += Tok.Px(20);
            box = new PInput();
            box.Backdrop = Tok.P.Surface;
            box.Value = value ?? "";
            box.SetBounds(pad, y, w, Tok.Px(42));
            Controls.Add(box);
            return y + Tok.Px(50);
        }

        private void Save()
        {
            string name = _name.Value.Trim();
            string alias = _alias.Value.Trim();
            string group = _group.Value.Trim();
            string icon = _icon.Value.Trim();

            if (icon.Length > 0 && !File.Exists(icon))
            {
                _error.Text = "图标文件不存在：" + icon;
                return;
            }

            Lib.Meta m = Lib.Ensure(_it.Id);

            // 自定义项目：目标可改（改了就等于换一条记录）
            if (_it.IsCustom && _target != null)
            {
                string newTarget = _target.Value.Trim();
                if (newTarget.Length == 0) { _error.Text = "目标不能为空"; return; }
                string kind = _it.Kind;
                if (kind == "url")
                {
                    if (newTarget.IndexOf("://", StringComparison.Ordinal) < 0) newTarget = "https://" + newTarget;
                    if (!Lib.IsSafeUrl(newTarget))
                    {
                        _error.Text = "网址格式无效（仅支持 http:// 或 https://）";
                        return;
                    }
                }
                else if (!File.Exists(newTarget) && !Directory.Exists(newTarget))
                {
                    _error.Text = "目标不存在：" + newTarget;
                    return;
                }
                if (!string.Equals(newTarget, _it.Target, StringComparison.OrdinalIgnoreCase))
                {
                    string id = "t:" + kind + ":" + newTarget;
                    Lib.MigrateHistory(_it.Id, id);
                    Lib.Remove(_it.Id);
                    m = Lib.Ensure(id);
                    m.Kind = kind;
                    m.Target = newTarget;
                    if (name.Length == 0) name = Lib.NameFromTarget(newTarget, kind);
                }
            }

            m.Name = name;
            m.Alias = alias;
            m.Group = group;
            m.Icon = icon;
            m.Fav = _fav.Checked;
            Lib.Save();

            Saved = true;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
