internal sealed partial class MainForm
{
    GettingStartedControl? gettingStarted;
    Control? historyList;

    Control BuildGettingStarted() => gettingStarted = new(Button, ChooseFolder, ShowFolderCheck);
}
