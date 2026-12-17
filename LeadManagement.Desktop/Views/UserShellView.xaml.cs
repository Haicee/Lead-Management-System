using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LeadManagement.Desktop.ViewModels;

namespace LeadManagement.Desktop.Views
{
    public partial class UserShellView : UserControl
    {
        public UserShellView()
        {
            InitializeComponent();
        }

        private void ExpandProfileNotes()
        {
            if (DataContext is MainViewModel mainVm && !mainVm.UserDashboard.IsProfileNotesExpanded)
            {
                mainVm.UserDashboard.IsProfileNotesExpanded = true;
            }
        }

        private void TxtProfileNotes_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            ExpandProfileNotes();
        }

        private void TxtProfileNotes_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            ExpandProfileNotes();
        }
    }
}

