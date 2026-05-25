namespace DummyApp;

public partial class Form1 : Form
{
    private TextBox InputName;
    private Button NextButton;
    private CheckBox AcceptCheckbox;
    private Label ReadyLabel;

    public Form1()
    {
        InitializeComponent();
        this.Text = "Dummy App for Safe Runner";
        this.Size = new Size(400, 300);

        InputName = new TextBox
        {
            Name = "InputName",
            Text = "",
            Location = new Point(50, 50),
            Size = new Size(200, 30),
            AccessibleName = "Name Input"
        };
        
        AcceptCheckbox = new CheckBox
        {
            Name = "AcceptCheckbox",
            Text = "Accept terms and conditions",
            Location = new Point(50, 100),
            Size = new Size(200, 30)
        };

        NextButton = new Button
        {
            Name = "NextButton",
            Text = "Next",
            Location = new Point(50, 150),
            Size = new Size(100, 40)
        };

        ReadyLabel = new Label
        {
            Name = "ReadyLabel",
            Text = "READY",
            Location = new Point(50, 200),
            Size = new Size(100, 30)
        };

        NextButton.Click += (s, e) => {
            ReadyLabel.Text = $"PROCESSED: {InputName.Text}";
            ReadyLabel.ForeColor = Color.Green;
        };

        this.Controls.Add(InputName);
        this.Controls.Add(AcceptCheckbox);
        this.Controls.Add(NextButton);
        this.Controls.Add(ReadyLabel);
    }
}
