using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using LeadManagement.Desktop.Models;
using LeadManagement.Desktop.Services;

namespace LeadManagement.Desktop.Views
{
    /// <summary>
    /// Independent, resizable window for viewing, editing, and highlighting client calling scripts.
    /// Supports rich styling from Word (.docx) including Bold, Italic, Underline,
    /// Highlights, Background Shading, and Colors without requiring Microsoft Word installed.
    /// Also supports PDF and plain text documents, and persists agent edits/highlights locally.
    /// </summary>
    public partial class ScriptViewerWindow : Window
    {
        private readonly ClientModel _client;
        private readonly string _rawContent;
        private readonly string _extractedText;
        private double _currentFontSize = 14;
        private bool _isInitializingDocument;
        private bool _isDirty;
        private readonly List<TextRange> _searchMatches = new();
        private int _currentMatchIndex = -1;

        public ScriptViewerWindow(ClientModel client, string? rawContent)
        {
            InitializeComponent();
            _client = client;
            _rawContent = rawContent ?? string.Empty;

            // Set Header details
            Title = $"{client.FullName} — Calling Script";
            TxtClientTitle.Text = $"{client.FullName} — Calling Script";
            TxtFileName.Text = string.IsNullOrWhiteSpace(client.ScriptName) ? "Untitled Script" : client.ScriptName;
            TxtFileSize.Text = string.IsNullOrWhiteSpace(client.ScriptSize) ? "" : client.ScriptSize;
            TxtFileType.Text = (Path.GetExtension(client.ScriptName ?? "")).TrimStart('.').ToUpperInvariant();
            if (string.IsNullOrEmpty(TxtFileType.Text)) TxtFileType.Text = "TXT";

            // Extract plain text for search and copy
            _extractedText = ScriptReaderService.ExtractText(client.ScriptName ?? "script.txt", _rawContent);

            // Load saved custom edits/highlights if present, otherwise build from original
            LoadScriptDocument();
            UpdateFontSize();

            Closing += ScriptViewerWindow_Closing;
        }

        private string GetSavedScriptPath()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LeadManagementSystem",
                "Scripts");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, $"client_{_client.Id}_script.xamlpkg");
        }

        private void LoadScriptDocument()
        {
            _isInitializingDocument = true;
            try
            {
                string savedPath = GetSavedScriptPath();
                if (File.Exists(savedPath))
                {
                    try
                    {
                        var doc = new FlowDocument();
                        var range = new TextRange(doc.ContentStart, doc.ContentEnd);
                        using (var fs = File.OpenRead(savedPath))
                        {
                            range.Load(fs, DataFormats.XamlPackage);
                        }
                        TxtScriptBody.Document = doc;
                        _isDirty = false;
                        TxtStatus.Text = "Loaded your saved edits & highlights • Click Reset to restore original.";
                        return;
                    }
                    catch
                    {
                        // Fall back to original if saved file is corrupted
                    }
                }

                TxtScriptBody.Document = ScriptReaderService.BuildFlowDocument(_client.ScriptName ?? "script.docx", _rawContent);
                _isDirty = false;
                TxtStatus.Text = "Ready • You can edit, highlight, resize, or pin this window while making calls.";
            }
            finally
            {
                _isInitializingDocument = false;
            }
        }

        private bool SaveScriptDocument(bool showStatus = true)
        {
            try
            {
                string savedPath = GetSavedScriptPath();
                var range = new TextRange(TxtScriptBody.Document.ContentStart, TxtScriptBody.Document.ContentEnd);
                using (var fs = File.Create(savedPath))
                {
                    range.Save(fs, DataFormats.XamlPackage);
                }
                _isDirty = false;
                if (showStatus)
                {
                    TxtStatus.Text = "✓ Script edits & highlights saved.";
                }
                return true;
            }
            catch (Exception ex)
            {
                if (showStatus)
                {
                    TxtStatus.Text = $"Could not save script: {ex.Message}";
                }
                return false;
            }
        }

        private void ScriptViewerWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_isDirty)
            {
                SaveScriptDocument(showStatus: false);
            }
        }

        private void TxtScriptBody_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isInitializingDocument) return;
            _isDirty = true;
        }

        private void BtnHighlight_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not string hex) return;

            if (TxtScriptBody.Selection.IsEmpty)
            {
                TxtStatus.Text = "Select text in the script first to highlight it.";
                return;
            }

            try
            {
                var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
                TxtScriptBody.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, brush);
                _isDirty = true;
                TxtScriptBody.Focus();
                TxtStatus.Text = "✓ Highlight applied.";
            }
            catch (Exception ex)
            {
                TxtStatus.Text = $"Highlight error: {ex.Message}";
            }
        }

        private void BtnClearHighlight_Click(object sender, RoutedEventArgs e)
        {
            if (TxtScriptBody.Selection.IsEmpty)
            {
                TxtStatus.Text = "Select highlighted text first to clear its highlight.";
                return;
            }

            TxtScriptBody.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, Brushes.Transparent);
            _isDirty = true;
            TxtScriptBody.Focus();
            TxtStatus.Text = "✓ Highlight cleared.";
        }

        private void BtnSaveScript_Click(object sender, RoutedEventArgs e)
        {
            SaveScriptDocument(showStatus: true);
        }

        private void BtnResetScript_Click(object sender, RoutedEventArgs e)
        {
            var result = MessageBox.Show(
                this,
                "Reset this script back to the original uploaded version? Any local edits and highlights will be removed.",
                "Reset Calling Script",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes) return;

            try
            {
                string savedPath = GetSavedScriptPath();
                if (File.Exists(savedPath))
                {
                    File.Delete(savedPath);
                }
            }
            catch
            {
                // Ignore file deletion issues and reload original
            }

            _isInitializingDocument = true;
            try
            {
                TxtScriptBody.Document = ScriptReaderService.BuildFlowDocument(_client.ScriptName ?? "script.docx", _rawContent);
                UpdateFontSize();
                _isDirty = false;
                TxtStatus.Text = "↺ Restored original script.";
            }
            finally
            {
                _isInitializingDocument = false;
            }
        }

        private void BtnPinTop_Checked(object sender, RoutedEventArgs e)
        {
            Topmost = true;
            TxtStatus.Text = "📌 Pinned on Top • Window will stay visible over Zoom and other apps.";
        }

        private void BtnPinTop_Unchecked(object sender, RoutedEventArgs e)
        {
            Topmost = false;
            TxtStatus.Text = "Ready • Unpinned.";
        }

        private void BtnFontInc_Click(object sender, RoutedEventArgs e)
        {
            if (_currentFontSize < 28)
            {
                _currentFontSize += 1.5;
                UpdateFontSize();
            }
        }

        private void BtnFontDec_Click(object sender, RoutedEventArgs e)
        {
            if (_currentFontSize > 10)
            {
                _currentFontSize -= 1.5;
                UpdateFontSize();
            }
        }

        private void UpdateFontSize()
        {
            TxtScriptBody.FontSize = _currentFontSize;
            TxtFontSize.Text = $"{_currentFontSize:0.#}pt";
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            string query = TxtSearch.Text?.Trim() ?? string.Empty;
            _searchMatches.Clear();
            _currentMatchIndex = -1;

            if (string.IsNullOrEmpty(query))
            {
                TxtScriptBody.Selection.Select(TxtScriptBody.Document.ContentStart, TxtScriptBody.Document.ContentStart);
                TxtStatus.Text = "Ready • You can edit, highlight, resize, or pin this window while making calls.";
                return;
            }

            FindAllMatchesInDocument(query);
            if (_searchMatches.Count > 0)
            {
                SelectMatchAtIndex(0);
            }
            else
            {
                TxtStatus.Text = $"'{query}' not found.";
            }
        }

        private void TxtSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (_searchMatches.Count > 0)
                {
                    if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                        NavigateMatch(-1);
                    else
                        NavigateMatch(1);
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                TxtSearch.Text = string.Empty;
                e.Handled = true;
            }
        }

        private void BtnFindNext_Click(object sender, RoutedEventArgs e) => NavigateMatch(1);

        private void BtnFindPrev_Click(object sender, RoutedEventArgs e) => NavigateMatch(-1);

        private void NavigateMatch(int delta)
        {
            if (_searchMatches.Count == 0) return;
            int next = (_currentMatchIndex + delta) % _searchMatches.Count;
            if (next < 0) next += _searchMatches.Count;
            SelectMatchAtIndex(next);
        }

        private void SelectMatchAtIndex(int index)
        {
            if (index < 0 || index >= _searchMatches.Count) return;
            _currentMatchIndex = index;
            var match = _searchMatches[index];

            // Note: do NOT call TxtScriptBody.Focus() here so typing in TxtSearch is uninterrupted.
            // IsInactiveSelectionHighlightEnabled="True" keeps the selection highlighted in the RichTextBox.
            TxtScriptBody.Selection.Select(match.Start, match.End);
            if (match.Start.Parent is FrameworkContentElement fe)
            {
                fe.BringIntoView();
            }
            else if (match.Start.Paragraph != null)
            {
                match.Start.Paragraph.BringIntoView();
            }

            string query = TxtSearch.Text?.Trim() ?? string.Empty;
            TxtStatus.Text = $"Match {index + 1} of {_searchMatches.Count} for '{query}'.";
        }

        private void FindAllMatchesInDocument(string query)
        {
            TextPointer? current = TxtScriptBody.Document.ContentStart;
            while (current != null && current.CompareTo(TxtScriptBody.Document.ContentEnd) < 0)
            {
                if (current.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
                {
                    string textRun = current.GetTextInRun(LogicalDirection.Forward);
                    int searchFrom = 0;
                    while (searchFrom < textRun.Length)
                    {
                        int index = textRun.IndexOf(query, searchFrom, StringComparison.OrdinalIgnoreCase);
                        if (index < 0) break;

                        TextPointer? matchStart = current.GetPositionAtOffset(index);
                        TextPointer? matchEnd = current.GetPositionAtOffset(index + query.Length);
                        if (matchStart != null && matchEnd != null)
                        {
                            _searchMatches.Add(new TextRange(matchStart, matchEnd));
                        }
                        searchFrom = index + query.Length;
                    }
                }
                current = current.GetNextContextPosition(LogicalDirection.Forward);
            }
        }

        private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            TxtSearch.Text = string.Empty;
            TxtSearch.Focus();
            TxtStatus.Text = "Ready • You can edit, highlight, resize, or pin this window while making calls.";
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string textToCopy = _extractedText;
                if (string.IsNullOrWhiteSpace(textToCopy) && TxtScriptBody.Document != null)
                {
                    var range = new TextRange(TxtScriptBody.Document.ContentStart, TxtScriptBody.Document.ContentEnd);
                    textToCopy = range.Text;
                }

                if (!string.IsNullOrEmpty(textToCopy))
                {
                    Clipboard.SetText(textToCopy);
                    TxtStatus.Text = "✓ Script copied to clipboard!";
                }
            }
            catch (Exception ex)
            {
                TxtStatus.Text = $"Copy error: {ex.Message}";
            }
        }

        private void BtnOpenExternal_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string fileName = _client.ScriptName ?? "Calling_Script.txt";
                if (string.IsNullOrWhiteSpace(fileName)) fileName = "Calling_Script.txt";

                string tempFolder = Path.Combine(Path.GetTempPath(), "LMS_Scripts");
                Directory.CreateDirectory(tempFolder);
                string tempPath = Path.Combine(tempFolder, fileName);

                string ext = Path.GetExtension(fileName).ToLowerInvariant();
                bool isText = ext == ".txt" || ext == ".md" || ext == ".rtf" || ext == ".csv";

                if (isText)
                {
                    File.WriteAllText(tempPath, _extractedText);
                }
                else
                {
                    byte[] bytes = ScriptReaderService.IsBase64(_rawContent) 
                        ? Convert.FromBase64String(_rawContent) 
                        : System.Text.Encoding.UTF8.GetBytes(_rawContent);
                    File.WriteAllBytes(tempPath, bytes);
                }

                Process.Start(new ProcessStartInfo(tempPath) { UseShellExecute = true });
                TxtStatus.Text = $"Opened in system viewer: '{fileName}'";
            }
            catch (Exception ex)
            {
                TxtStatus.Text = $"Could not open file: {ex.Message}";
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
