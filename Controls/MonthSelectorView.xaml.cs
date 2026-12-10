using System.Windows.Input;
namespace ACS_View.Controls;
public partial class MonthSelectorView:ContentView
{
    public MonthSelectorView()=>InitializeComponent();
    public static readonly BindableProperty TitleProperty=BindableProperty.Create(nameof(Title),typeof(string),typeof(MonthSelectorView),"");
    public string Title {get=>(string)GetValue(TitleProperty);set=>SetValue(TitleProperty,value);}
    public static readonly BindableProperty PreviousCommandProperty=BindableProperty.Create(nameof(PreviousCommand),typeof(ICommand),typeof(MonthSelectorView),null);
    public ICommand PreviousCommand {get=>(ICommand)GetValue(PreviousCommandProperty);set=>SetValue(PreviousCommandProperty,value);}
    public static readonly BindableProperty NextCommandProperty=BindableProperty.Create(nameof(NextCommand),typeof(ICommand),typeof(MonthSelectorView),null);
    public ICommand NextCommand {get=>(ICommand)GetValue(NextCommandProperty);set=>SetValue(NextCommandProperty,value);}
    public static readonly BindableProperty CanGoPreviousProperty=BindableProperty.Create(nameof(CanGoPrevious),typeof(bool),typeof(MonthSelectorView),false);
    public bool CanGoPrevious {get=>(bool)GetValue(CanGoPreviousProperty);set=>SetValue(CanGoPreviousProperty,value);}
    public static readonly BindableProperty CanGoNextProperty=BindableProperty.Create(nameof(CanGoNext),typeof(bool),typeof(MonthSelectorView),false);
    public bool CanGoNext {get=>(bool)GetValue(CanGoNextProperty);set=>SetValue(CanGoNextProperty,value);}
}
