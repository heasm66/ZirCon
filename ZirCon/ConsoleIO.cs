using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.IO;
using System.Threading;
using System.Windows.Markup;
using ZMachine;

namespace ZirCon
{
    public class ConsoleIO : IZMachineIO
    {
        private readonly string _filename;
        private string _saveFilename = "";
        private readonly ConsoleColor _defaultFore;
        private readonly ConsoleColor _defaultBack;

        private int split;
        private bool topWin;
        private int topWinX = 1, topWinY = 1, bottomWinX = 1, bottomWinY = 1;
        private (ConsoleColor fg, ConsoleColor bg) TopWinColor = (ConsoleColor.Gray, ConsoleColor.Black);
        private (ConsoleColor fg, ConsoleColor bg) bottomWinColor = (ConsoleColor.Gray, ConsoleColor.Black);
        private bool reverse, emphasis;
        private const uint STYLE_FLAG = 0x80000000;
        private bool buffering = true;
        private int bufferLength;
        private readonly List<uint> buffer = new List<uint>();
        private int previousCursorTop;
        private int lineCount;
        private int prevWinWidth, prevWinHeight;
        private bool scrollFromBottom = false;
        private const int MAX_COMMAND_HISTORY = 15;
        private readonly List<string> history = new List<string>();
        private ushort top_line_win_1 = 0;
        public event EventHandler SizeChanged;

        public ConsoleIO(string filename)
        {
            _filename = filename;
            Console.Title = $"ZirCon - {_filename}";
            Console.SetBufferSize(Console.WindowWidth, Console.WindowHeight);
            Console.SetCursorPosition(0, Console.WindowHeight-1);
            previousCursorTop = 0;
            lineCount = 0;
            _defaultFore = Console.ForegroundColor;
            _defaultBack = Console.BackgroundColor;
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.InputEncoding = System.Text.Encoding.UTF8;
        }

        public bool HideMorePrompts { get; set; }

        public bool ScrollFromBottom
        {
            get => scrollFromBottom;

            set
            {
                if (scrollFromBottom != value)
                {
                    scrollFromBottom = value;

                    SaveCursorPos();

                    if (value)
                    {
                        if (bottomWinX == 1 && bottomWinY == 1)
                            bottomWinY = Console.WindowHeight - split;
                    }
                    else
                    {
                        if (bottomWinX == 1 && bottomWinY == Console.WindowHeight - split)
                            bottomWinY = 1;
                    }

                    RestoreCursorPos();
                }
            }
        }

        public byte WidthChars => (byte)Console.WindowWidth;
        public ushort WidthUnits => (ushort)Console.WindowWidth;
        public byte HeightChars => (byte)Console.WindowHeight;
        public ushort HeightUnits => (ushort)Console.WindowHeight;
        public byte FontHeight => 1;
        public byte FontWidth => 1;
        public bool StatusLineAvailable => true;
        public bool ScreenSplitAvailable => true;
        public bool VariablePitchAvailable => true;
        public bool ColoursAvailable => true;
        public bool PictureDisplayAvailable => false;
        public bool BoldfaceAvailable => true;
        public bool ItalicAvailable => true;
        public bool FixedSpaceAvailable => false;
        public bool SoundAvailable => false;
        public bool TimedInputAvailable => true;
        public byte DefaultForeground => 9; // white
        public byte DefaultBackground => 2; // black
        public ushort CurrentX => (ushort)(Console.GetCursorPosition().Left - Console.WindowLeft + 1);
        public ushort CurrentY => (ushort)(Console.GetCursorPosition().Top - Console.WindowTop + 1 - (topWin ? 0 : split));

        public void Print(string s)
        {
            if (topWin || !buffering)
            {
                foreach (var ch in s)
                {
                    CheckScroll((char)ch);
                    Console.Write(ch);
                    CheckMore();
                }
            }
            else
            {
                foreach (var ch in s)
                    BufferedPutChar(ch);
            }
        }

        private void BufferedPutChar(char ch)
        {
            if (ch == ' ' || ch == '\n')
            {
                if (Console.CursorLeft + bufferLength >= Console.WindowWidth)
                {
                    CheckScroll('\n');
                    Console.Write('\n');
                    CheckMore();
                }

                FlushBuffer();
                CheckScroll(ch);
                Console.Write(ch);
                CheckMore();
                return;
            }

            if (bufferLength == 0)
            {
                var (fg, bg) = GetConsoleColors();
                buffer.Add(STYLE_FLAG | ((uint)bg << 16) | (uint)fg);
            }
            buffer.Add(ch);
            bufferLength++;
        }

        public string Read(int max)
        {
            FlushBuffer();
            lineCount = 0;

            int leftStop = Console.CursorLeft;

            var historyIndex = history.Count;
            var currentEntry = string.Empty;

            string s = string.Empty;
            ConsoleKeyInfo key = new ConsoleKeyInfo();

            do
            {
                int position = Console.CursorLeft - leftStop;

                if (Console.KeyAvailable)
                {
                    key = Console.ReadKey(true);
                    switch (key.Key)
                    {
                        case ConsoleKey.Backspace:
                            if (s.Length > 0 && Console.CursorLeft > leftStop)
                            {
                                position--;
                                s = s.Remove(position, 1);
                                Console.Write(key.KeyChar);
                                Console.Write(s.Substring(position));
                                Console.Write(' ');
                                Console.CursorLeft -= s.Substring(position).Length + 1;
                            }
                            break;
                        case ConsoleKey.Delete:
                            if (Console.CursorLeft < (s.Length + leftStop))
                            {
                                s = s.Remove(position, 1);
                                Console.Write(s.Substring(position));
                                Console.Write(' ');
                                Console.CursorLeft -= s.Substring(position).Length + 1;
                            }
                            break;
                        case ConsoleKey.LeftArrow:
                            if (Console.CursorLeft > leftStop)
                                Console.CursorLeft -= 1;
                            break;
                        case ConsoleKey.RightArrow:
                            if (Console.CursorLeft < (s.Length + leftStop))
                                Console.CursorLeft += 1;
                            break;
                        case ConsoleKey.Home:
                            Console.CursorLeft = leftStop;
                            break;
                        case ConsoleKey.End:
                            Console.CursorLeft = leftStop + s.Length;
                            break;
                        case ConsoleKey.Enter:
                            break;
                        case ConsoleKey.Escape:
                            Console.CursorLeft = leftStop;
                            for (int i = 0; i < s.Length; i++)
                                Console.Write(' ');
                            s = string.Empty;
                            Console.CursorLeft = leftStop;
                            break;
                        case ConsoleKey.UpArrow:
                            if (historyIndex > 0 && history.Count > 0)
                            {
                                if (historyIndex == history.Count) currentEntry = s;
                                Console.CursorLeft = leftStop;
                                for (int i = 0; i < s.Length; i++)
                                    Console.Write(' ');
                                Console.CursorLeft = leftStop;
                                historyIndex--;
                                s = history[historyIndex];
                                Console.Write(s);
                            }
                            break;
                        case ConsoleKey.DownArrow:
                            if (historyIndex < history.Count && history.Count > 0)
                            {
                                Console.CursorLeft = leftStop;
                                for (int i = 0; i < s.Length; i++)
                                    Console.Write(' ');
                                Console.CursorLeft = leftStop;
                                historyIndex++;
                                if (historyIndex == history.Count)
                                    s = currentEntry;
                                else
                                    s = history[historyIndex];
                                Console.Write(s);
                            }
                            break;
                        default:
                            if (key.KeyChar != '\0')
                            {
                                if (position < s.Length)
                                    s = s.Insert(position, key.KeyChar.ToString());
                                else
                                    s += key.KeyChar;
                                position++;
                                Console.Write(key.KeyChar);
                                Console.Write(s.Substring(position));
                                Console.CursorLeft -= s.Substring(position).Length;
                            }
                            break;
                    }
                }
            }
            while (key.Key != ConsoleKey.Enter);

            CheckScroll('\n');
            Console.WriteLine(string.Empty);

            history.Add(s);
            if (history.Count > MAX_COMMAND_HISTORY)
                history.RemoveAt(0);

            return s;
        }

        public char ReadChar(CancellationToken token)
        {
            FlushBuffer();
            lineCount = 0;
            while (!Console.KeyAvailable) if (token.IsCancellationRequested) token.ThrowIfCancellationRequested();
            ConsoleKeyInfo key = Console.ReadKey(true);
            if (key.KeyChar == '\0')
            {
                switch (key.Key) {
                    case ConsoleKey.Delete: return (char)8;
                    case ConsoleKey.Enter: return (char)13;
                    case ConsoleKey.Escape: return (char)27;
                    case ConsoleKey.UpArrow: return (char)129;
                    case ConsoleKey.DownArrow: return (char)130;
                    case ConsoleKey.LeftArrow: return (char)131;
                    case ConsoleKey.RightArrow: return (char)132;
                    case ConsoleKey.F1: return (char)133;
                    case ConsoleKey.F2: return (char)134;
                    case ConsoleKey.F3: return (char)135;
                    case ConsoleKey.F4: return (char)136;
                    case ConsoleKey.F5: return (char)137;
                    case ConsoleKey.F6: return (char)138;
                    case ConsoleKey.F7: return (char)139;
                    case ConsoleKey.F8: return (char)140;
                    case ConsoleKey.F9: return (char)141;
                    case ConsoleKey.F10: return (char)142;
                    case ConsoleKey.F11: return (char)143;
                    case ConsoleKey.F12: return (char)144;
                    case ConsoleKey.NumPad0: return (char)145;
                    case ConsoleKey.NumPad1: return (char)146;
                    case ConsoleKey.NumPad2: return (char)147;
                    case ConsoleKey.NumPad3: return (char)148;
                    case ConsoleKey.NumPad4: return (char)149;
                    case ConsoleKey.NumPad5: return (char)150;
                    case ConsoleKey.NumPad6: return (char)151;
                    case ConsoleKey.NumPad7: return (char)152;
                    case ConsoleKey.NumPad8: return (char)153;
                    case ConsoleKey.NumPad9: return (char)154;
                    default: return (char)0;
                }
            }
            return key.KeyChar;
        }

        public void SetCursor(ushort line, ushort column)
        {
            // only allowed when topWin window is selected
            if (topWin)
            {
                line += top_line_win_1;   // adjust for ShowStatus in v3

                if (column < 1)
                    column = 1;
                else if (column > Console.WindowWidth)
                    column = (ushort)Console.WindowWidth;

                if (line < 1)
                    line = 1;

                if (line > split)
                    SplitWindow(line);

                Console.SetCursorPosition(column - 1 + Console.WindowLeft, line - 1 + Console.WindowTop);
            }
        }

        public void SetWindow(ushort window)
        {
            SaveCursorPos();

            switch (window)
            {
                case 0:
                    topWin = false;
                    break;

                case 1:
                    topWin = true;
                    topWinX = 1;
                    topWinY = 1 + top_line_win_1;
                    break;

                default:
                    return;
            }

            RestoreCursorPos();
            SetConsoleColors();
        }

        public void EraseWindow(ushort num)
        {
            // Convert ushort to signed short
            short window = (short)(num&0xffff);
            if (num > 32767) window = (short)(((num^0xffff)+1)*-1);

            var oldReverse = reverse;
            try
            {
                reverse = false;
                SetConsoleColors();

                if (window < 1)
                {
                    buffer.Clear();
                    bufferLength = 0;
                }

                if (window < 0)
                {
                    // -1 = erase all and unsplit, -2 = erase all but keep split
                    // both select the lower window and move its cursor to the top left
                    Console.Clear();

                    if (window == -1)
                        split = 0;

                    topWin = false;
                    bottomWinX = 1;
                    bottomWinY = scrollFromBottom ? Console.WindowHeight - split : 1;
                    Console.SetCursorPosition(bottomWinX - 1 + Console.WindowLeft, bottomWinY - 1 + split + Console.WindowTop);
                    return;
                }

                SaveCursorPos();

                if (window == 0)
                {
                    // erase lower
                    var height = Console.WindowHeight;
                    var width = Console.WindowWidth;
                    var startat = 0;

                    if (split > 0)
                    {
                        /* we have to move the topWin window's contents down one line, because
                         * clearing the lower window will cause the whole console to scroll.
                         * this is flickery, but there doesn't seem to be a better way. */
                        /* actually, there is an alternative: keep the entire contents of the
                         * topWin window in an offscreen buffer, then clear the entire screen
                         * and repaint the topWin window. */
                        Console.MoveBufferArea(0, 0, width, split, 0, 1);
                        startat = split + 1;
                    }

                    Console.BackgroundColor = bottomWinColor.bg;
                    for (var i = startat; i < height; i++)
                    {
                        Console.SetCursorPosition(Console.WindowLeft, i + Console.WindowTop);
                        for (var j = 0; j < width; j++)
                            Console.Write(' ');
                    }

                    bottomWinX = 1;
                    bottomWinY = 1;
                }
                else if (window == 1)
                {
                    // erase topWin
                    var height = split;
                    var width = Console.WindowWidth;
                    Console.BackgroundColor = TopWinColor.bg;
                    for (var i = 0; i < height; i++)
                    {
                        Console.SetCursorPosition(Console.WindowLeft, i + Console.WindowTop);
                        for (var j = 0; j < width; j++)
                            Console.Write(' ');
                    }

                    topWinX = 1;
                    topWinY = 1;
                }
            }
            finally
            {
                reverse = oldReverse;
                SetConsoleColors();
            }

            // restore cursor
            RestoreCursorPos();
        }

        public void BufferMode(bool buffer)
        {
            if(buffering && !buffer) FlushBuffer();
            buffering = buffer;
        }

        public void SplitWindow(ushort lines)
        {
            lines += top_line_win_1;   // adjust for ShowStatus in v3

            if (lines < 0)
                lines = 0;

            var oldSplit = split;
            var oldYlower = bottomWinY;

            split = Math.Min(lines, Console.WindowHeight);

            SaveCursorPos();

            if (!topWin)
            {
                oldYlower = (Console.CursorTop - Console.WindowTop + 1) - oldSplit;
                bottomWinY = oldYlower + oldSplit - split;
            }

            if (split == 0)
            {
                topWinX = 1;
                topWinY = 1;
                topWin = false;
            }
            else
            {
                if (topWinY > split)
                {
                    topWinX = 1;
                    topWinY = 1 + top_line_win_1;
                }

                if ((oldYlower + oldSplit) <= split)

                {
                    bottomWinY = Math.Min(split + 1, Console.WindowHeight);
                }
            }

            RestoreCursorPos();
        }

        public void ShowStatus(string location, ushort score, ushort turns, bool useTime)
        {
            top_line_win_1 = 1;     // ShowStatus is only valid in v3 and therefore topline must be protected if SplitWindow is called (Seastalker)

            if (split < 1) SplitWindow(1);

            bool oldReverse = reverse;
            bool oldEmphasis = emphasis;
            emphasis = false;
            reverse = true;

            SetWindow(1);
            SetCursor(0, 1);
            Console.Write(" ");
            Console.Write(location.PadRight(Console.WindowWidth - 1, ' '));

            // Format as in Frotz
            if (useTime)
            {
                if (Console.WindowWidth < 55)
                    Console.SetCursorPosition(Console.WindowWidth - 15, 0);
                else
                    Console.SetCursorPosition(Console.WindowWidth - 20, 0);
                Console.Write("Time: ");
                Console.Write(((score + 11) % 12 + 1).ToString().PadLeft(2));
                Console.Write(' ');
                Console.Write(turns.ToString().PadLeft(2));
                if (score < 12) Console.Write(" am"); else Console.Write(" pm");
            }
            else
            {
                if (Console.WindowWidth < 55)
                {
                    Console.SetCursorPosition(Console.WindowWidth - 15, 0);
                    Console.Write("S: {0}",score.ToString());
                    Console.SetCursorPosition(Console.WindowWidth - 8, 0);
                    Console.Write("M: {0}", turns.ToString());
                }
                else
                {
                    Console.SetCursorPosition(Console.WindowWidth - 30, 0);
                    Console.Write("Score: {0}", score.ToString());
                    Console.SetCursorPosition(Console.WindowWidth - 14, 0);
                    Console.Write("Moves: {0}", turns.ToString());
                }
            }

            emphasis = oldEmphasis;
            reverse = oldReverse;
            SetWindow(0);
        }

        public void SetTextStyle(TextStyle textStyle)
        {
            switch (textStyle)
            {
                case TextStyle.Roman:
                    reverse = false;
                    emphasis = false;
                    break;
                case TextStyle.Reverse:
                    reverse = true;
                    break;
                case TextStyle.Bold:
                    emphasis = true;
                    break;
                case TextStyle.Italic:
                    emphasis = true;
                    break;
                case TextStyle.FixedPitch:
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(textStyle), textStyle, null);
            }

            if (topWin || !buffering)
                SetConsoleColors();
            else
                {
                    var (fg, bg) = GetConsoleColors();
                    buffer.Add(STYLE_FLAG | ((uint)bg << 16) | (uint)fg);
                }
        }

        public void SetColor(ZColor foreground, ZColor background)
        {
            ref var winColors = ref WindowColors(topWin);

            winColors.fg = ZColorToConsoleColor(foreground, true);
            winColors.bg = ZColorToConsoleColor(background, false);

            SetConsoleColors();
        }

        private ConsoleColor EmphasizeColor(ConsoleColor color)
        {
            return color switch
            {
                ConsoleColor.Black => ConsoleColor.DarkGray,
                ConsoleColor.DarkRed => ConsoleColor.Red,
                ConsoleColor.DarkGreen => ConsoleColor.Green,
                ConsoleColor.DarkYellow => ConsoleColor.Yellow,
                ConsoleColor.DarkBlue => ConsoleColor.Blue,
                ConsoleColor.DarkMagenta => ConsoleColor.Magenta,
                ConsoleColor.DarkCyan => ConsoleColor.Cyan,
                ConsoleColor.Gray => ConsoleColor.White,
                _ => color,
            };
        }

        public void SoundEffect(ushort number)
        {
            if(number == 1)
                Console.Beep(2000, 300);
            else if(number == 2)
                Console.Beep(250, 300);
            else
                throw new Exception("Sound > 2");
        }

        public void Quit()
        {
        }

        private ConsoleColor ZColorToConsoleColor(ZColor c, bool fore)
        {
            switch (c)
            {
                case ZColor.PixelUnderCursor:
                case ZColor.Current:
                    return fore ? Console.ForegroundColor : Console.BackgroundColor;
                case ZColor.Default:
                    return fore ? _defaultFore : _defaultBack;
                case ZColor.Black:
                    return ConsoleColor.Black;
                case ZColor.Red:
                    return ConsoleColor.Red;
                case ZColor.Green:
                    return ConsoleColor.Green;
                case ZColor.Yellow:
                    return ConsoleColor.Yellow;
                case ZColor.Blue:
                    return ConsoleColor.Blue;
                case ZColor.Magenta:
                    return ConsoleColor.Magenta;
                case ZColor.Cyan:
                    return ConsoleColor.Cyan;
                case ZColor.White:
                    return ConsoleColor.White;
                case ZColor.DarkishGrey:
                    return ConsoleColor.DarkGray;
                case ZColor.LightGrey:
                    return ConsoleColor.Gray;
                case ZColor.MediumGrey:
                    return ConsoleColor.Gray;
                case ZColor.DarkGrey:
                    return ConsoleColor.DarkGray;
            }
            return Console.ForegroundColor;
        }

        public bool Save(Stream s)
        {
            FlushBuffer();
            lineCount = 0;
            if (_saveFilename == "") _saveFilename = Path.GetFileNameWithoutExtension(_filename) + ".sav";
            Console.Write($"Enter a file name (\".\" to cancel) [{_saveFilename}]: ");
            string input = Console.ReadLine();
            if (input == ".") return false;
            if (input == "") input = _saveFilename;
            if (!input.ToLower().EndsWith(".sav")) input += ".sav";

            if (File.Exists(input))
            {
                Console.Write("Overwrite existing file (y/n)? ");
                string overwrite = Console.ReadLine().ToLower();
                if (overwrite != "y" && overwrite != "yes") return false;
            }

            FileStream fs = File.Create(input);
            s.CopyTo(fs);
            fs.Close();
            _saveFilename = input;
            return true;
        }

        public Stream Restore()
        {
            FlushBuffer();
            lineCount = 0;
            if (_saveFilename == "") _saveFilename = Path.GetFileNameWithoutExtension(_filename) + ".sav";
            Console.Write($"Enter a file name (\".\" to cancel) [{_saveFilename}]: ");
            string input = Console.ReadLine();
            if (input == ".") return null;
            if (input == "") input = _saveFilename;
            if (!File.Exists(input)) return null;
            _saveFilename = input;
            FileStream fs = File.OpenRead(_saveFilename);
            return fs;
        }

        private void RestoreCursorPos()
        {
            int x, y;

            if (topWin)
            {
                x = topWinX - 1;
                y = topWinY - 1;
            }
            else
            {
                x = bottomWinX - 1;
                y = bottomWinY - 1 + split;
            }

            x = Math.Min(Math.Max(x, 0), Console.WindowWidth - 1);
            y = Math.Min(Math.Max(y, 0), Console.WindowHeight - 1);
            Console.SetCursorPosition(x + Console.WindowLeft, y + Console.WindowTop);
        }

        private void SaveCursorPos()
        {
            if (topWin)
            {
                topWinX = Console.CursorLeft - Console.WindowLeft + 1;
                topWinY = Console.CursorTop - Console.WindowTop + 1;
            }
            else
            {
                bottomWinX = Console.CursorLeft - Console.WindowLeft + 1;
                bottomWinY = Console.CursorTop - Console.WindowTop - split + 1;
            }
        }

        private ref (ConsoleColor fg, ConsoleColor bg) WindowColors(bool upper)
        {
            if (upper)
                return ref TopWinColor;

            return ref bottomWinColor;
        }

        private (ConsoleColor fg, ConsoleColor bg) GetConsoleColors()
        {
            var result = WindowColors(topWin);

            if (emphasis)
                result.fg = EmphasizeColor(result.fg);

            if (reverse)
                (result.fg, result.bg) = (result.bg, result.fg);

            return result;
        }

        private void SetConsoleColors()
        {
            var (fg, bg) = GetConsoleColors();
            Console.BackgroundColor = bg;
            Console.ForegroundColor = fg;
        }

        private void FlushBuffer()
        {
            // first, take the opportunity to check for console resize
            if (Console.WindowWidth != prevWinWidth || Console.WindowHeight != prevWinHeight)
            {
                prevWinWidth = Console.WindowWidth;
                prevWinHeight = Console.WindowHeight;
                SizeChanged?.Invoke(this, EventArgs.Empty);
            }

            // then flush the buffer
            foreach (var item in buffer)
            {
                if ((item & STYLE_FLAG) == 0)
                {
                    CheckScroll((char)item);
                    Console.Write((char)item);
                    CheckMore();
                }
                else
                {
                    Console.ForegroundColor = (ConsoleColor)(item & 0xFFFF);
                    Console.BackgroundColor = (ConsoleColor)((item >> 16) & 0x7FFF);
                }
            }

            buffer.RemoveRange(0, buffer.Count);
            bufferLength = 0;
        }

        private void CheckScroll(char c)
        {
            if (split > 0 && c == '\n' && (Console.CursorTop == Console.BufferHeight - 1))
                Console.MoveBufferArea(0, 0, Console.BufferWidth, split, 0, 1);
        }

        private void CheckMore()
        {
            if (!HideMorePrompts && !topWin && Console.CursorLeft == 0)
            {
                if (Console.CursorTop != previousCursorTop) lineCount++;
                previousCursorTop = Console.CursorTop;

                if (lineCount >= Console.WindowHeight - split - 1)
                {
                    Console.Write("-- more --");
                    Console.ReadKey(true);

                    // erase the prompt
                    Console.Write("\b\b\b\b\b\b\b\b\b\b");
                    Console.Write("          ");
                    Console.Write("\b\b\b\b\b\b\b\b\b\b");

                    lineCount = 0;
                }
            }
        }
    }
}

