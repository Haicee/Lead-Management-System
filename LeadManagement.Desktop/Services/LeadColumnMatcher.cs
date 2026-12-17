using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using ClosedXML.Excel;
using LeadManagement.Desktop.Models;

namespace LeadManagement.Desktop.Services
{
    /// <summary>
    /// Intelligent header matching and data sanitization engine for Lead spreadsheet imports.
    /// Accurately matches columns based on aliases, prevents collisions, and self-corrects
    /// swapped codes/descriptions (e.g. NAICS code vs description, SIC code vs description).
    /// </summary>
    public static class LeadColumnMatcher
    {
        public class ColumnMapping
        {
            public int BusinessNameIndex { get; set; } = -1;
            public int ContactNameIndex { get; set; } = -1;
            public int TitleIndex { get; set; } = -1;
            public int AddressIndex { get; set; } = -1;
            public int CityIndex { get; set; } = -1;
            public int CountyIndex { get; set; } = -1;
            public int StateIndex { get; set; } = -1;
            public int ZipCodeIndex { get; set; } = -1;
            public int CellNumberIndex { get; set; } = -1;
            public int FaxIndex { get; set; } = -1;
            public int AnnualSalesIndex { get; set; } = -1;
            public int NumberOfEmployeesIndex { get; set; } = -1;
            public int WebsiteIndex { get; set; } = -1;
            public int EmailIndex { get; set; } = -1;
            public int SicCodeIndex { get; set; } = -1;
            public int SicDescriptionIndex { get; set; } = -1;
            public int NaicsCodeIndex { get; set; } = -1;
            public int NaicsDescriptionIndex { get; set; } = -1;
            public int StatusIndex { get; set; } = -1;

            // Extra CRM fields (for client leads)
            public int CallDateIndex { get; set; } = -1;
            public int CallDispositionIndex { get; set; } = -1;
            public int AssignedAgentIndex { get; set; } = -1;
            public int NotesIndex { get; set; } = -1;
            public int CallCountIndex { get; set; } = -1;
        }

        /// <summary>
        /// Normalizes raw header strings for flexible comparison.
        /// </summary>
        public static string NormalizeHeader(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var text = raw.Trim().ToLowerInvariant();
            text = text.Replace("_", " ").Replace("-", " ").Replace(".", " ").Replace("/", " ").Replace("\\", " ");
            text = Regex.Replace(text, @"[^\w\s]", " ");
            text = Regex.Replace(text, @"\s+", " ").Trim();
            return text;
        }

        /// <summary>
        /// Analyzes a list of normalized column headers and identifies the best column index for each lead field.
        /// Guaranteed: No cross-field contamination (e.g. Business Name will never steal Contact Name).
        /// </summary>
        public static ColumnMapping MapColumns(IReadOnlyList<string> headers)
        {
            var mapping = new ColumnMapping();
            int count = headers.Count;
            if (count == 0) return mapping;

            var normalized = headers.Select(NormalizeHeader).ToList();
            var claimed = new HashSet<int>();

            int MatchBest(string[] exactAliases, string[] looseAliases, string[] excludeKeywords)
            {
                // Pass 1: Exact alias matches among unclaimed columns
                for (int i = 0; i < count; i++)
                {
                    if (claimed.Contains(i)) continue;
                    var h = normalized[i];
                    if (string.IsNullOrEmpty(h)) continue;

                    // If header contains any forbidden keyword, skip
                    if (excludeKeywords.Any(ex => h.Contains(ex, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    foreach (var exact in exactAliases)
                    {
                        if (string.Equals(h, exact, StringComparison.OrdinalIgnoreCase))
                        {
                            claimed.Add(i);
                            return i;
                        }
                    }
                }

                // Pass 2: Loose substring matches among unclaimed columns
                for (int i = 0; i < count; i++)
                {
                    if (claimed.Contains(i)) continue;
                    var h = normalized[i];
                    if (string.IsNullOrEmpty(h)) continue;

                    if (excludeKeywords.Any(ex => h.Contains(ex, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    foreach (var loose in looseAliases)
                    {
                        if (h.Contains(loose, StringComparison.OrdinalIgnoreCase))
                        {
                            claimed.Add(i);
                            return i;
                        }
                    }
                }

                return -1;
            }

            // 1. High-precision Business Name (must not match contact/person)
            mapping.BusinessNameIndex = MatchBest(
                new[] { "business name", "company name", "business", "company", "businessname", "companyname", "account name", "organization", "firm name", "legal name", "client business", "biz name" },
                new[] { "business name", "company name", "account name", "firm name", "business", "company" },
                new[] { "contact", "person", "owner", "individual", "rep", "agent", "title", "sic", "naics" }
            );

            // 2. High-precision Contact Name (must not match business/company)
            mapping.ContactNameIndex = MatchBest(
                new[] { "contact name", "contact person", "contact_name", "contactname", "full name", "fullname", "person name", "person", "contact full name", "customer name", "owner name", "lead contact", "contact", "name" },
                new[] { "contact name", "contact person", "full name", "person name", "contact" },
                new[] { "business", "company", "account", "firm", "sic", "naics", "title", "address", "city" }
            );

            // Fallback: If header is literally "name" and unclaimed, use as Contact Name
            if (mapping.ContactNameIndex < 0)
            {
                for (int i = 0; i < count; i++)
                {
                    if (!claimed.Contains(i) && normalized[i] == "name")
                    {
                        claimed.Add(i);
                        mapping.ContactNameIndex = i;
                        break;
                    }
                }
            }

            // 3. SIC Code vs Description
            mapping.SicCodeIndex = MatchBest(
                new[] { "sic code", "siccode", "primary sic code", "primary sic", "sic" },
                new[] { "sic code", "siccode" },
                new[] { "description", "desc", "title", "name", "industry", "heading" }
            );

            mapping.SicDescriptionIndex = MatchBest(
                new[] { "sic description", "sic desc", "sic description heading", "sic title", "sic name", "sic industry", "line of business", "industry" },
                new[] { "sic description", "sic desc", "sic industry", "industry" },
                new[] { "code", "num", "id" }
            );

            // If SIC code was still not found but there's a column with just "sic", claim it as code
            if (mapping.SicCodeIndex < 0)
            {
                for (int i = 0; i < count; i++)
                {
                    if (!claimed.Contains(i) && normalized[i] == "sic")
                    {
                        claimed.Add(i);
                        mapping.SicCodeIndex = i;
                        break;
                    }
                }
            }

            // 4. NAICS Code vs Description
            mapping.NaicsCodeIndex = MatchBest(
                new[] { "naics code", "naicscode", "primary naics code", "primary naics", "naics" },
                new[] { "naics code", "naicscode" },
                new[] { "description", "desc", "title", "name", "industry" }
            );

            mapping.NaicsDescriptionIndex = MatchBest(
                new[] { "naics description", "naics desc", "naics title", "naics name", "naics industry", "naics industry description" },
                new[] { "naics description", "naics desc", "naics industry" },
                new[] { "code", "num", "id" }
            );

            // If NAICS code was still not found but there's a column with just "naics", claim it as code
            if (mapping.NaicsCodeIndex < 0)
            {
                for (int i = 0; i < count; i++)
                {
                    if (!claimed.Contains(i) && normalized[i] == "naics")
                    {
                        claimed.Add(i);
                        mapping.NaicsCodeIndex = i;
                        break;
                    }
                }
            }

            // 5. Title / Position (must not match "disposition" / "composition")
            mapping.TitleIndex = MatchBest(
                new[] { "title", "job title", "job_title", "jobtitle", "position", "contact title", "owner title", "role", "designation" },
                new[] { "job title", "position", "title" },
                new[] { "sic", "naics", "book", "page", "disposition", "composition", "dispo" }
            );

            // 6. Cell Number / Phone
            mapping.CellNumberIndex = MatchBest(
                new[] { "cell number", "cell phone", "phone number", "phone no", "phone_no", "phoneno", "phone", "cell", "telephone", "mobile", "tel", "primary phone" },
                new[] { "phone", "cell", "mobile", "telephone" },
                new[] { "fax" }
            );

            // 7. Fax
            mapping.FaxIndex = MatchBest(
                new[] { "fax", "fax number", "fax_no", "facsimile", "faxphone" },
                new[] { "fax" },
                Array.Empty<string>()
            );

            // 8. Address
            mapping.AddressIndex = MatchBest(
                new[] { "address", "street address", "street", "address 1", "address1", "billing address", "physical address", "location address" },
                new[] { "address", "street" },
                new[] { "email", "web", "ip", "state", "city", "county" }
            );

            // 9. City
            mapping.CityIndex = MatchBest(
                new[] { "city", "town", "municipality", "locality" },
                new[] { "city", "town" },
                Array.Empty<string>()
            );

            // 10. County
            mapping.CountyIndex = MatchBest(
                new[] { "county", "parish", "borough" },
                new[] { "county" },
                new[] { "country" }
            );

            // 11. State
            mapping.StateIndex = MatchBest(
                new[] { "state", "province", "st", "region" },
                new[] { "state" },
                new[] { "status" }
            );

            // 12. Zip Code
            mapping.ZipCodeIndex = MatchBest(
                new[] { "zip code", "zip_code", "zip", "zipcode", "postal code", "postal", "postcode", "pincode" },
                new[] { "zip", "postal" },
                Array.Empty<string>()
            );

            // 13. Annual Sales
            mapping.AnnualSalesIndex = MatchBest(
                new[] { "annual sales", "annual revenue", "sales", "revenue", "sales volume", "annualsales", "turnover" },
                new[] { "annual sales", "revenue", "sales" },
                Array.Empty<string>()
            );

            // 14. Number of Employees
            mapping.NumberOfEmployeesIndex = MatchBest(
                new[] { "number of employee", "number of employees", "no of employees", "no employee", "no_employee", "no employees", "employees", "employee count", "num employees", "headcount", "employee" },
                new[] { "employee", "headcount" },
                Array.Empty<string>()
            );

            // 15. Website
            mapping.WebsiteIndex = MatchBest(
                new[] { "website", "web", "url", "site", "domain", "web address", "company website", "web page", "homepage" },
                new[] { "website", "web", "url", "domain" },
                new[] { "email" }
            );

            // 16. Email
            mapping.EmailIndex = MatchBest(
                new[] { "email", "e mail", "email address", "contact email" },
                new[] { "email", "e mail" },
                Array.Empty<string>()
            );

            // 17. Status
            mapping.StatusIndex = MatchBest(
                new[] { "status", "lead status", "pipeline status" },
                new[] { "status" },
                new[] { "state" }
            );

            // 18. CRM / Client fields
            mapping.CallDateIndex = MatchBest(
                new[] { "date", "call date", "appointment date", "lead date" },
                new[] { "date" },
                Array.Empty<string>()
            );

            mapping.CallDispositionIndex = MatchBest(
                new[] { "call disposition", "call composition", "disposition", "composition", "call status", "dispo" },
                new[] { "disposition", "composition" },
                Array.Empty<string>()
            );

            mapping.AssignedAgentIndex = MatchBest(
                new[] { "agent assigned", "assigned agent", "agent name", "agent" },
                new[] { "agent" },
                Array.Empty<string>()
            );

            mapping.NotesIndex = MatchBest(
                new[] { "notes", "note", "call notes", "comments", "remarks" },
                new[] { "notes", "note", "comment" },
                Array.Empty<string>()
            );

            mapping.CallCountIndex = MatchBest(
                new[] { "of call", "of calls", "of cal", "of", "# of cal", "# of call", "# of calls", "call count", "number of call", "number of calls", "calls" },
                new[] { "call count", "calls" },
                Array.Empty<string>()
            );

            return mapping;
        }

        /// <summary>
        /// Scans the first few rows of a parsed spreadsheet to locate the actual header row
        /// (handles files with title banners, notes, or blank rows above the column headers).
        /// </summary>
        public static (int HeaderRowIndex, ColumnMapping Mapping) DetectHeaderRow(IReadOnlyList<string[]> rows, int maxScanRows = 15)
        {
            if (rows == null || rows.Count == 0)
            {
                return (0, new ColumnMapping());
            }

            int limit = Math.Min(maxScanRows, rows.Count);
            int bestIdx = 0;
            ColumnMapping bestMapping = MapColumns(rows[0]);
            int bestScore = ScoreMapping(bestMapping);

            for (int i = 1; i < limit; i++)
            {
                var row = rows[i];
                if (row == null || row.All(string.IsNullOrWhiteSpace)) continue;

                var candidate = MapColumns(row);
                int score = ScoreMapping(candidate);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestIdx = i;
                    bestMapping = candidate;
                }
            }

            // Require at least 2 recognized columns to trust a non-zero header row
            if (bestIdx > 0 && bestScore < 2)
            {
                return (0, MapColumns(rows[0]));
            }

            return (bestIdx, bestMapping);
        }

        private static int ScoreMapping(ColumnMapping m)
        {
            int score = 0;
            if (m.BusinessNameIndex >= 0) score += 2;
            if (m.CellNumberIndex >= 0) score += 2;
            if (m.ContactNameIndex >= 0) score++;
            if (m.TitleIndex >= 0) score++;
            if (m.AddressIndex >= 0) score++;
            if (m.CityIndex >= 0) score++;
            if (m.CountyIndex >= 0) score++;
            if (m.StateIndex >= 0) score++;
            if (m.ZipCodeIndex >= 0) score++;
            if (m.EmailIndex >= 0) score++;
            if (m.WebsiteIndex >= 0) score++;
            if (m.FaxIndex >= 0) score++;
            if (m.AnnualSalesIndex >= 0) score++;
            if (m.NumberOfEmployeesIndex >= 0) score++;
            if (m.SicCodeIndex >= 0) score++;
            if (m.SicDescriptionIndex >= 0) score++;
            if (m.NaicsCodeIndex >= 0) score++;
            if (m.NaicsDescriptionIndex >= 0) score++;
            if (m.CallDateIndex >= 0) score++;
            if (m.CallDispositionIndex >= 0) score++;
            if (m.AssignedAgentIndex >= 0) score++;
            if (m.NotesIndex >= 0) score++;
            if (m.CallCountIndex >= 0) score++;
            return score;
        }

        private static bool LooksLikeNumericCode(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            var trimmed = s.Trim();
            int digits = trimmed.Count(char.IsDigit);
            int letters = trimmed.Count(char.IsLetter);
            return digits >= 2 && letters == 0;
        }

        private static bool LooksLikeTextDescription(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            return s.Trim().Any(char.IsLetter);
        }

        /// <summary>
        /// Populates a LeadModel from parsed row parts using the column mapping,
        /// and applies intelligent self-healing / validation for swapped codes and descriptions.
        /// </summary>
        public static LeadModel BuildLead(
            string[] parts,
            ColumnMapping mapping,
            int rowId,
            string defaultStatus = "New Lead",
            string batchName = "")
        {
            string Get(int index, string def = "")
            {
                if (index >= 0 && index < parts.Length)
                {
                    var val = parts[index].Trim();
                    return string.IsNullOrEmpty(val) ? def : val;
                }
                return def;
            }

            var bName = Get(mapping.BusinessNameIndex);
            if (string.IsNullOrWhiteSpace(bName))
            {
                bName = $"Unnamed Business #{rowId}";
            }

            var cName = Get(mapping.ContactNameIndex);
            var title = Get(mapping.TitleIndex);
            var sicCode = Get(mapping.SicCodeIndex);
            var sicDesc = Get(mapping.SicDescriptionIndex);
            var naicsCode = Get(mapping.NaicsCodeIndex);
            var naicsDesc = Get(mapping.NaicsDescriptionIndex);

            // ─── SELF-HEALING 1: NAICS Code vs Description Swapped ───
            // If the NAICS Code field contains words/letters (e.g. "INSURANCE AGENCIES") 
            // and NAICS Description contains digits (e.g. "524210"): SWAP THEM!
            if (LooksLikeTextDescription(naicsCode) && LooksLikeNumericCode(naicsDesc))
            {
                var temp = naicsCode;
                naicsCode = naicsDesc;
                naicsDesc = temp;
            }
            else if (!LooksLikeNumericCode(naicsCode) && LooksLikeNumericCode(naicsDesc))
            {
                // naicsCode is empty or text, but naicsDesc has the code
                if (string.IsNullOrEmpty(naicsCode))
                {
                    naicsCode = naicsDesc;
                    naicsDesc = string.Empty;
                }
            }

            // If NAICS Code and NAICS Description are identical digits (e.g. both "561790")
            if (naicsCode.Equals(naicsDesc, StringComparison.OrdinalIgnoreCase) && LooksLikeNumericCode(naicsCode))
            {
                // NAICS Description should be empty or found in another cell rather than duplicating the code
                naicsDesc = string.Empty;
            }

            // ─── SELF-HEALING 2: SIC Code vs Description Swapped ───
            // If the SIC Code field contains text (e.g. "CLEANING SERVICES") 
            // and SIC Description contains numeric digits (e.g. "76991700"): SWAP THEM!
            if (LooksLikeTextDescription(sicCode) && LooksLikeNumericCode(sicDesc))
            {
                var temp = sicCode;
                sicCode = sicDesc;
                sicDesc = temp;
            }
            else if (LooksLikeTextDescription(sicCode) && string.IsNullOrEmpty(sicDesc))
            {
                // SIC Code has description text, and description is empty -> move it to description
                sicDesc = sicCode;
                sicCode = string.Empty;
            }
            else if (sicCode.Equals(sicDesc, StringComparison.OrdinalIgnoreCase) && LooksLikeTextDescription(sicCode))
            {
                // Both contain description text (e.g. "CLEANING SERVICES")
                // Keep description, search row for actual numeric SIC code if available
                string foundCode = string.Empty;
                for (int i = 0; i < parts.Length; i++)
                {
                    if (i == mapping.CellNumberIndex || i == mapping.ZipCodeIndex || i == mapping.FaxIndex)
                        continue;
                    var p = parts[i].Trim();
                    if (LooksLikeNumericCode(p) && p.Length >= 4 && p.Length <= 8 && p != naicsCode)
                    {
                        foundCode = p;
                        break;
                    }
                }
                sicCode = foundCode;
            }

            // ─── SELF-HEALING 3: Contact Name vs Business Name ───
            // Contact Name must not be header artifacts or duplicate of business name if business name was copied
            if (!string.IsNullOrWhiteSpace(cName))
            {
                var clean = cName.Trim();
                if (clean.Equals("contact name", StringComparison.OrdinalIgnoreCase) ||
                    clean.Equals("contact", StringComparison.OrdinalIgnoreCase) ||
                    clean.Equals("contact_name", StringComparison.OrdinalIgnoreCase) ||
                    clean.Equals("name", StringComparison.OrdinalIgnoreCase))
                {
                    cName = string.Empty;
                }
                else if (clean.Equals(bName, StringComparison.OrdinalIgnoreCase))
                {
                    // If contact name is literally identical to business name, check if there's an actual contact column
                    // or if it was duplicated by a bad prior import
                    cName = string.Empty;
                }
            }

            var statusVal = Get(mapping.StatusIndex);
            if (string.IsNullOrWhiteSpace(statusVal))
            {
                statusVal = defaultStatus;
            }

            int callCount = 0;
            var rawCalls = Get(mapping.CallCountIndex);
            if (!string.IsNullOrEmpty(rawCalls) && double.TryParse(rawCalls, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var parsedCallsD) && parsedCallsD >= 0)
            {
                callCount = (int)Math.Round(parsedCallsD);
            }

            var rawCallDate = Get(mapping.CallDateIndex);
            if (!string.IsNullOrEmpty(rawCallDate) &&
                double.TryParse(rawCallDate, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var oaDate) &&
                oaDate >= 20000 && oaDate <= 75000)
            {
                try
                {
                    rawCallDate = DateTime.FromOADate(oaDate).ToString("MM/dd/yy", System.Globalization.CultureInfo.InvariantCulture);
                }
                catch { /* Keep original string if out of range */ }
            }

            return new LeadModel
            {
                Id                = rowId,
                BatchName         = batchName,
                CallDate          = rawCallDate,
                CallDisposition   = Get(mapping.CallDispositionIndex),
                AssignedAgent     = Get(mapping.AssignedAgentIndex),
                Notes             = Get(mapping.NotesIndex),
                CallCount         = callCount,
                BusinessName      = bName,
                ContactName       = cName,
                Title             = title,
                Address           = Get(mapping.AddressIndex),
                City              = Get(mapping.CityIndex),
                County            = Get(mapping.CountyIndex),
                State             = Get(mapping.StateIndex, "NE"),
                ZipCode           = Get(mapping.ZipCodeIndex),
                CellNumber        = Get(mapping.CellNumberIndex),
                Fax               = Get(mapping.FaxIndex),
                AnnualSales       = Get(mapping.AnnualSalesIndex, "Less than 500,000"),
                NumberOfEmployees = Get(mapping.NumberOfEmployeesIndex, "1 to 4"),
                Website           = Get(mapping.WebsiteIndex),
                Email             = Get(mapping.EmailIndex),
                SicCode           = sicCode,
                SicDescription    = sicDesc,
                NaicsCode         = naicsCode,
                NaicsDescription  = naicsDesc,
                Status            = statusVal
            };
        }

        /// <summary>
        /// Reads all lines from a CSV or text file with FileShare.ReadWrite enabled.
        /// This allows the file to be read even if it is currently open in Microsoft Excel or another program.
        /// </summary>
        public static string[] ReadAllLinesShared(string path)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(fs, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                var lines = new List<string>();
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    lines.Add(line);
                }
                return lines.ToArray();
            }
            catch (IOException ex) when (ex.Message.Contains("used by another process", StringComparison.OrdinalIgnoreCase) ||
                                       ex.Message.Contains("being used", StringComparison.OrdinalIgnoreCase))
            {
                var fileName = Path.GetFileName(path);
                throw new IOException($"The file '{fileName}' is currently open and locked by another application. Please save and close the file, then try again.", ex);
            }
        }

        /// <summary>
        /// Loads an Excel workbook (.xlsx/.xls) into memory with FileShare.ReadWrite enabled.
        /// This allows the file to be parsed even if it is currently open in Microsoft Excel.
        /// </summary>
        public static XLWorkbook OpenWorkbookShared(string path)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var ms = new MemoryStream();
                fs.CopyTo(ms);
                ms.Position = 0;
                return new XLWorkbook(ms);
            }
            catch (IOException ex) when (ex.Message.Contains("used by another process", StringComparison.OrdinalIgnoreCase) ||
                                       ex.Message.Contains("being used", StringComparison.OrdinalIgnoreCase))
            {
                var fileName = Path.GetFileName(path);
                throw new IOException($"The file '{fileName}' is currently open and locked by another application. Please save and close the file, then try again.", ex);
            }
        }

        /// <summary>
        /// <summary>
        /// Reads all rows from the first non-empty worksheet of an Excel file (.xlsx or XML/HTML-based .xls).
        /// </summary>
        public static List<string[]> ReadExcelRows(string path, CancellationToken token = default)
        {
            var sheets = ReadExcelSheets(path, token);
            return sheets.Count > 0 ? sheets[0].Rows : new List<string[]>();
        }

        /// <summary>
        /// Reads all non-empty worksheets from an Excel file (.xlsx or XML/HTML-based .xls) as (SheetName, Rows) pairs.
        /// Skips completely empty sheets and automatically falls back to direct OpenXML ZipArchive reading
        /// when ClosedXML rejects >255-char metadata. Returns an empty list if the file or all sheets are empty.
        /// </summary>
        public static List<(string SheetName, List<string[]> Rows)> ReadExcelSheets(string path, CancellationToken token = default)
        {
            byte[] bytes;
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var ms = new MemoryStream();
                fs.CopyTo(ms);
                bytes = ms.ToArray();
            }
            catch (IOException ex) when (ex.Message.Contains("used by another process", StringComparison.OrdinalIgnoreCase) ||
                                       ex.Message.Contains("being used", StringComparison.OrdinalIgnoreCase))
            {
                var fileName = Path.GetFileName(path);
                throw new IOException($"The file '{fileName}' is currently open and locked by another application. Please save and close the file, then try again.", ex);
            }

            if (bytes.Length == 0)
            {
                return new List<(string, List<string[]>)>();
            }

            // ZIP archive (.xlsx / .xlsm)
            if (bytes.Length >= 2 && bytes[0] == (byte)'P' && bytes[1] == (byte)'K')
            {
                try
                {
                    using var ms = new MemoryStream(bytes);
                    using var workbook = new XLWorkbook(ms);
                    var sheets = new List<(string SheetName, List<string[]> Rows)>();

                    foreach (var worksheet in workbook.Worksheets)
                    {
                        if (token.IsCancellationRequested) return sheets;

                        var usedRange = worksheet.RangeUsed();
                        if (usedRange == null) continue;

                        var xlRows = usedRange.RowsUsed().ToList();
                        if (xlRows.Count == 0) continue;

                        int colCount = usedRange.ColumnCount();
                        if (colCount <= 0) continue;

                        var rows = new List<string[]>(xlRows.Count);
                        foreach (var row in xlRows)
                        {
                            if (token.IsCancellationRequested) return sheets;
                            var parts = new string[colCount];
                            bool hasAnyValue = false;
                            for (int c = 0; c < colCount; c++)
                            {
                                var cell = row.Cell(c + 1);
                                if (cell.IsEmpty())
                                {
                                    parts[c] = string.Empty;
                                    continue;
                                }
                                var val = cell.GetFormattedString().Trim();
                                if (string.IsNullOrEmpty(val) && cell.HasHyperlink)
                                {
                                    val = cell.GetHyperlink().ExternalAddress?.ToString()?.Trim() ?? string.Empty;
                                }
                                parts[c] = val;
                                if (!string.IsNullOrWhiteSpace(val)) hasAnyValue = true;
                            }
                            if (hasAnyValue)
                            {
                                rows.Add(parts);
                            }
                        }

                        if (rows.Count > 0)
                        {
                            sheets.Add((worksheet.Name, rows));
                        }
                    }

                    return sheets;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // ClosedXML can throw on >255-char table headers, data validations, or hyperlinks.
                    // Fall back to direct OpenXML XML streaming, which has no 255-char metadata limit.
                    using var ms = new MemoryStream(bytes);
                    return ReadAllXlsxSheetsViaOpenXml(ms, token);
                }
            }

            // Legacy binary .xls (OLE2 compound document: D0 CF 11 E0)
            if (bytes.Length >= 4 && bytes[0] == 0xD0 && bytes[1] == 0xCF && bytes[2] == 0x11 && bytes[3] == 0xE0)
            {
                throw new InvalidOperationException(
                    "Legacy binary .xls format is not supported directly. Please open the file in Excel and save it as .xlsx or .csv, then try again.");
            }

            // Text-based .xls exports (HTML table or XML SpreadsheetML 2003)
            string textPreview = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 4096)).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            if (textPreview.StartsWith("<", StringComparison.Ordinal))
            {
                string fullText = Encoding.UTF8.GetString(bytes);
                List<string[]> rows;
                if (textPreview.IndexOf("<Workbook", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    textPreview.IndexOf("schemas-microsoft-com:office:spreadsheet", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    rows = ReadSpreadsheetMlRows(fullText, token);
                }
                else
                {
                    rows = ReadHtmlTableRows(fullText, token);
                }

                return rows.Count > 0
                    ? new List<(string, List<string[]>)> { ("Sheet1", rows) }
                    : new List<(string, List<string[]>)>();
            }

            throw new InvalidOperationException("Unsupported or unrecognized Excel file format. Please save as .xlsx or .csv and try again.");
        }

        private static List<(string SheetName, List<string[]> Rows)> ReadAllXlsxSheetsViaOpenXml(Stream stream, CancellationToken token)
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

            // 1. Load SharedStrings if present
            var sharedStrings = new List<string>();
            var ssEntry = GetZipEntryIgnoreCase(zip, "xl/sharedStrings.xml");
            if (ssEntry != null)
            {
                using var ssStream = ssEntry.Open();
                using var reader = XmlReader.Create(ssStream, new XmlReaderSettings { IgnoreWhitespace = false });
                var sb = new StringBuilder();
                bool inSi = false;
                bool inT = false;
                bool inRPh = false;
                while (reader.Read())
                {
                    if (token.IsCancellationRequested) break;
                    if (reader.NodeType == XmlNodeType.Element)
                    {
                        if (reader.LocalName == "si")
                        {
                            sb.Clear();
                            if (reader.IsEmptyElement)
                            {
                                sharedStrings.Add(string.Empty);
                                inSi = false;
                            }
                            else
                            {
                                inSi = true;
                            }
                        }
                        else if (inSi && reader.LocalName == "rPh")
                        {
                            inRPh = !reader.IsEmptyElement;
                        }
                        else if (inSi && !inRPh && reader.LocalName == "t")
                        {
                            inT = !reader.IsEmptyElement;
                        }
                    }
                    else if (inT && (reader.NodeType == XmlNodeType.Text ||
                                     reader.NodeType == XmlNodeType.SignificantWhitespace ||
                                     reader.NodeType == XmlNodeType.Whitespace ||
                                     reader.NodeType == XmlNodeType.CDATA))
                    {
                        sb.Append(reader.Value);
                    }
                    else if (reader.NodeType == XmlNodeType.EndElement)
                    {
                        if (reader.LocalName == "t") inT = false;
                        else if (reader.LocalName == "rPh") inRPh = false;
                        else if (reader.LocalName == "si" && inSi)
                        {
                            sharedStrings.Add(sb.ToString());
                            inSi = false;
                            inT = false;
                            inRPh = false;
                        }
                    }
                }
            }

            // 2. Resolve all worksheet paths and read each non-empty sheet
            var sheetInfos = ResolveAllWorksheetPaths(zip);
            var sheets = new List<(string SheetName, List<string[]> Rows)>();
            foreach (var (sheetName, sheetPath) in sheetInfos)
            {
                if (token.IsCancellationRequested) break;
                var sheetEntry = GetZipEntryIgnoreCase(zip, sheetPath);
                if (sheetEntry == null) continue;

                var rows = ReadOpenXmlWorksheet(zip, sheetEntry, sheetPath, sharedStrings, token);
                if (rows.Count > 0)
                {
                    sheets.Add((sheetName, rows));
                }
            }
            return sheets;
        }

        private static List<string[]> ReadOpenXmlWorksheet(
            ZipArchive zip,
            ZipArchiveEntry sheetEntry,
            string sheetPath,
            List<string> sharedStrings,
            CancellationToken token)
        {

            // 3. Load external hyperlinks for this sheet if present
            var relsPath = GetRelsPath(sheetPath);
            var relTargets = LoadRelationships(zip, relsPath);
            var cellHyperlinks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // 4. Parse worksheet rows & cells
            var rawRows = new List<Dictionary<int, string>>();
            int maxColIndex = -1;

            using (var sheetStream = sheetEntry.Open())
            using (var reader = XmlReader.Create(sheetStream, new XmlReaderSettings { IgnoreWhitespace = false }))
            {
                Dictionary<int, string>? currentRow = null;
                while (reader.Read())
                {
                    if (token.IsCancellationRequested) break;

                    if (reader.NodeType == XmlNodeType.Element)
                    {
                        if (reader.LocalName == "row")
                        {
                            currentRow = new Dictionary<int, string>();
                        }
                        else if (reader.LocalName == "c" && currentRow != null)
                        {
                            string cellRef = reader.GetAttribute("r") ?? string.Empty;
                            string cellType = reader.GetAttribute("t") ?? string.Empty;
                            int colIdx = !string.IsNullOrEmpty(cellRef)
                                ? GetColumnIndexFromCellRef(cellRef)
                                : (currentRow.Count > 0 ? currentRow.Keys.Max() + 1 : 0);

                            if (colIdx > maxColIndex) maxColIndex = colIdx;

                            string value = string.Empty;
                            if (!reader.IsEmptyElement)
                            {
                                using var sub = reader.ReadSubtree();
                                var vBuilder = new StringBuilder();
                                var isBuilder = new StringBuilder();
                                bool inV = false;
                                bool inT = false;
                                bool hasV = false;
                                while (sub.Read())
                                {
                                    if (sub.NodeType == XmlNodeType.Element)
                                    {
                                        if (sub.LocalName == "v" && !sub.IsEmptyElement)
                                        {
                                            inV = true;
                                            hasV = true;
                                        }
                                        else if (sub.LocalName == "t" && !sub.IsEmptyElement)
                                        {
                                            inT = true;
                                        }
                                    }
                                    else if (sub.NodeType == XmlNodeType.Text ||
                                             sub.NodeType == XmlNodeType.SignificantWhitespace ||
                                             sub.NodeType == XmlNodeType.Whitespace ||
                                             sub.NodeType == XmlNodeType.CDATA)
                                    {
                                        if (inV) vBuilder.Append(sub.Value);
                                        else if (inT) isBuilder.Append(sub.Value);
                                    }
                                    else if (sub.NodeType == XmlNodeType.EndElement)
                                    {
                                        if (sub.LocalName == "v") inV = false;
                                        else if (sub.LocalName == "t") inT = false;
                                    }
                                }

                                string? vVal = hasV ? vBuilder.ToString() : null;
                                if (cellType == "s" && int.TryParse(vVal, out int ssIdx) && ssIdx >= 0 && ssIdx < sharedStrings.Count)
                                {
                                    value = sharedStrings[ssIdx];
                                }
                                else if (cellType == "inlineStr")
                                {
                                    value = isBuilder.ToString();
                                }
                                else if (cellType == "b")
                                {
                                    value = vVal == "1" ? "TRUE" : "FALSE";
                                }
                                else if (string.IsNullOrEmpty(cellType) && !string.IsNullOrEmpty(vVal))
                                {
                                    // Clean up whole-number floats like "1.0", "77081.0", or "7.136698618E9"
                                    if (double.TryParse(vVal, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double numVal) &&
                                        Math.Abs(numVal % 1) < 1e-9 &&
                                        Math.Abs(numVal) < 1e15)
                                    {
                                        value = ((long)Math.Round(numVal)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                                    }
                                    else
                                    {
                                        value = vVal;
                                    }
                                }
                                else
                                {
                                    value = vVal ?? isBuilder.ToString();
                                }
                            }

                            if (!string.IsNullOrEmpty(cellRef) && !string.IsNullOrEmpty(value))
                            {
                                currentRow[colIdx] = value.Trim();
                            }
                            else if (!string.IsNullOrEmpty(cellRef))
                            {
                                currentRow[colIdx] = string.Empty;
                            }
                        }
                        else if (reader.LocalName == "hyperlink")
                        {
                            string? hRef = reader.GetAttribute("ref");
                            string? rId = reader.GetAttribute("id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships")
                                          ?? reader.GetAttribute("r:id");
                            if (!string.IsNullOrEmpty(hRef) && !string.IsNullOrEmpty(rId) && relTargets.TryGetValue(rId, out var target))
                            {
                                cellHyperlinks[hRef] = target;
                            }
                        }
                    }
                    else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "row" && currentRow != null)
                    {
                        if (currentRow.Count > 0)
                        {
                            rawRows.Add(currentRow);
                        }
                        currentRow = null;
                    }
                }
            }

            if (rawRows.Count == 0 || maxColIndex < 0)
            {
                return new List<string[]>();
            }

            int colCount = maxColIndex + 1;
            var result = new List<string[]>(rawRows.Count);
            for (int r = 0; r < rawRows.Count; r++)
            {
                var dict = rawRows[r];
                var arr = new string[colCount];
                for (int c = 0; c < colCount; c++)
                {
                    dict.TryGetValue(c, out var v);
                    arr[c] = v ?? string.Empty;
                }
                result.Add(arr);
            }

            // Apply hyperlink URLs for cells whose text was empty
            if (cellHyperlinks.Count > 0)
            {
                foreach (var kv in cellHyperlinks)
                {
                    var (rowIdx, colIdx) = ParseCellRef(kv.Key);
                    if (rowIdx >= 0 && rowIdx < result.Count && colIdx >= 0 && colIdx < colCount && string.IsNullOrEmpty(result[rowIdx][colIdx]))
                    {
                        result[rowIdx][colIdx] = kv.Value;
                    }
                }
            }

            return result;
        }

        private static ZipArchiveEntry? GetZipEntryIgnoreCase(ZipArchive zip, string path)
        {
            string normalized = path.TrimStart('/').Replace('\\', '/');
            return zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals(normalized, StringComparison.OrdinalIgnoreCase));
        }

        private static List<(string Name, string Path)> ResolveAllWorksheetPaths(ZipArchive zip)
        {
            var result = new List<(string Name, string Path)>();
            var wbEntry = GetZipEntryIgnoreCase(zip, "xl/workbook.xml");
            if (wbEntry != null)
            {
                var rels = LoadRelationships(zip, "xl/_rels/workbook.xml.rels");
                using var s = wbEntry.Open();
                using var reader = XmlReader.Create(s);
                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "sheet")
                    {
                        string name = reader.GetAttribute("name") ?? $"Sheet{result.Count + 1}";
                        string? relId = reader.GetAttribute("id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships")
                                        ?? reader.GetAttribute("r:id");
                        if (!string.IsNullOrEmpty(relId) && rels.TryGetValue(relId, out var target))
                        {
                            target = target.TrimStart('/');
                            if (!target.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
                            {
                                target = "xl/" + target;
                            }
                            result.Add((name, target));
                        }
                    }
                }
            }

            if (result.Count == 0)
            {
                result.Add(("Sheet1", "xl/worksheets/sheet1.xml"));
            }
            return result;
        }

        private static string GetRelsPath(string partPath)
        {
            int idx = partPath.LastIndexOf('/');
            if (idx < 0) return "_rels/" + partPath + ".rels";
            return partPath.Substring(0, idx + 1) + "_rels/" + partPath.Substring(idx + 1) + ".rels";
        }

        private static Dictionary<string, string> LoadRelationships(ZipArchive zip, string relsPath)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var entry = GetZipEntryIgnoreCase(zip, relsPath);
            if (entry == null) return map;

            using var s = entry.Open();
            using var reader = XmlReader.Create(s);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Relationship")
                {
                    string? id = reader.GetAttribute("Id");
                    string? target = reader.GetAttribute("Target");
                    if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(target))
                    {
                        map[id] = target;
                    }
                }
            }
            return map;
        }

        private static int GetColumnIndexFromCellRef(string cellRef)
        {
            int col = 0;
            foreach (char ch in cellRef)
            {
                if (char.IsLetter(ch))
                {
                    col = col * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
                }
                else
                {
                    break;
                }
            }
            return Math.Max(0, col - 1);
        }

        private static (int rowIdx, int colIdx) ParseCellRef(string cellRef)
        {
            int col = 0;
            int row = 0;
            foreach (char ch in cellRef)
            {
                if (char.IsLetter(ch))
                    col = col * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
                else if (char.IsDigit(ch))
                    row = row * 10 + (ch - '0');
            }
            return (row - 1, col - 1);
        }

        private static List<string[]> ReadSpreadsheetMlRows(string xml, CancellationToken token)
        {
            var rows = new List<string[]>();
            using var sr = new StringReader(xml);
            using var reader = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
            List<string>? currentRow = null;
            while (reader.Read())
            {
                if (token.IsCancellationRequested) break;
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Row")
                {
                    currentRow = new List<string>();
                }
                else if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Cell" && currentRow != null)
                {
                    string? indexAttr = reader.GetAttribute("Index", "urn:schemas-microsoft-com:office:spreadsheet") ?? reader.GetAttribute("ss:Index");
                    if (int.TryParse(indexAttr, out int idx) && idx > currentRow.Count + 1)
                    {
                        while (currentRow.Count < idx - 1) currentRow.Add(string.Empty);
                    }
                    string cellText = string.Empty;
                    if (!reader.IsEmptyElement)
                    {
                        using var sub = reader.ReadSubtree();
                        while (sub.Read())
                        {
                            if (sub.NodeType == XmlNodeType.Element && sub.LocalName == "Data")
                            {
                                cellText = sub.ReadElementContentAsString().Trim();
                            }
                        }
                    }
                    currentRow.Add(cellText);
                }
                else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "Row" && currentRow != null)
                {
                    rows.Add(currentRow.ToArray());
                    currentRow = null;
                }
            }
            return rows;
        }

        private static List<string[]> ReadHtmlTableRows(string html, CancellationToken token)
        {
            var rows = new List<string[]>();
            var trMatches = Regex.Matches(html, @"<tr\b[^>]*>(.*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            foreach (Match tr in trMatches)
            {
                if (token.IsCancellationRequested) break;
                var cells = new List<string>();
                var tdMatches = Regex.Matches(tr.Groups[1].Value, @"<t[dh]\b[^>]*>(.*?)</t[dh]>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                foreach (Match td in tdMatches)
                {
                    string text = Regex.Replace(td.Groups[1].Value, @"<[^>]+>", " ");
                    text = WebUtility.HtmlDecode(text).Trim();
                    cells.Add(text);
                }
                if (cells.Count > 0) rows.Add(cells.ToArray());
            }
            return rows;
        }
    }
}
