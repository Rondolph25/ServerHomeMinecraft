namespace ServerHome
{
    partial class Form_Terminal_Linux
    {
        // Required designer variable.
        private System.ComponentModel.IContainer components = null;

        // Clean up any resources being used.
        // disposing is true if managed resources should be disposed; otherwise, false.
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        // Required method for Designer support - do not modify the contents of this method with the code editor.
        private void InitializeComponent()
        {
            this.rtb_terminal = new System.Windows.Forms.RichTextBox();
            this.txtbox_terminal = new System.Windows.Forms.TextBox();
            this.SuspendLayout();
            // 
            // rtb_terminal
            // 
            this.rtb_terminal.BackColor = System.Drawing.SystemColors.MenuText;
            this.rtb_terminal.ForeColor = System.Drawing.Color.Green;
            this.rtb_terminal.Location = new System.Drawing.Point(0, -4);
            this.rtb_terminal.Name = "rtb_terminal";
            this.rtb_terminal.Size = new System.Drawing.Size(800, 429);
            this.rtb_terminal.TabIndex = 0;
            this.rtb_terminal.Text = "";
            // 
            // txtbox_terminal
            // 
            this.txtbox_terminal.Anchor = ((System.Windows.Forms.AnchorStyles)(((System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Left) | System.Windows.Forms.AnchorStyles.Right)));
            this.txtbox_terminal.Location = new System.Drawing.Point(0, 431);
            this.txtbox_terminal.Name = "txtbox_terminal";
            this.txtbox_terminal.Size = new System.Drawing.Size(800, 20);
            this.txtbox_terminal.TabIndex = 1;
            // 
            // Form_Terminal_Linux
            // 
            this.AutoScaleDimensions = new System.Drawing.SizeF(6F, 13F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.ClientSize = new System.Drawing.Size(800, 450);
            this.Controls.Add(this.txtbox_terminal);
            this.Controls.Add(this.rtb_terminal);
            this.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedSingle;
            this.MaximizeBox = false;
            this.Name = "Form_Terminal_Linux";
            this.Text = "Remote Linux Terminal";
            this.Load += new System.EventHandler(this.Form_Terminal_Linux_Load);
            this.ResumeLayout(false);
            this.PerformLayout();

        }

        #endregion

        private System.Windows.Forms.RichTextBox rtb_terminal;
        private System.Windows.Forms.TextBox txtbox_terminal;
    }
}