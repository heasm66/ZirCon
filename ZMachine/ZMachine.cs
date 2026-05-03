using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using static System.Net.Mime.MediaTypeNames;
using static System.Net.WebRequestMethods;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace ZMachine
{
	public class ZMachine
	{
		private const int ParentOffsetV3   = 4;
		private const int SiblingOffsetV3  = 5;
		private const int ChildOffsetV3    = 6;
		private const int PropertyOffsetV3 = 7;
		private const int ObjectSizeV3     = 9;
		private const int PropertyDefaultTableSizeV3 = 62;

		private const int ParentOffsetV5   = 6;
		private const int SiblingOffsetV5  = 8;
		private const int ChildOffsetV5    = 10;
		private const int PropertyOffsetV5 = 12;
		private const int ObjectSizeV5     = 14;
		private const int PropertyDefaultTableSizeV5 = 126;

		private int ParentOffset;
		private int SiblingOffset;
		private int ChildOffset;
		private int PropertyOffset;
		private int ObjectSize;
		private int PropertyDefaultTableSize;

		private const int Version = 0x00;
		private const int InitialPC = 0x06;
		private const int DictionaryOffset = 0x08;
		private const int ObjectTableOffset = 0x0a;
		private const int GlobalVarOffset = 0x0c;
		private const int StaticMemoryOffset = 0x0e;
		private const int AbbreviationTableOffset = 0x18;
        private const int FileLengthOffset = 0x1a;
        private const int ChecksumOffset = 0x1c;
        private const int AlphabetOffset = 0x34;
        private const int HeaderExtOffset = 0x36;

        private readonly IZMachineIO _io;
		private byte[] _memory;
		private byte[] _memoryOriginal;
        private Stream _file;
		private bool _running;
		private Random _random = new Random();

		private byte _version;
		private ushort _pc;
		private ushort _globals;
		private ushort _objectTable;
		private ushort _abbreviationsTable;
		private ushort _dictionary;
		private ushort _dynamicMemory;
		private ushort _alphabet;
		private ushort _unicodeTable;
		private ushort _readTextAddr;
		private ushort _readParseAddr;
		private bool _terminateOnInput;

		private Stack<ZStackFrame> _stack = new Stack<ZStackFrame>();
		private readonly Opcode[] _0Opcodes   = new Opcode[0x10];
		private readonly Opcode[] _1Opcodes   = new Opcode[0x10];
		private readonly Opcode[] _2Opcodes   = new Opcode[0x20];
		private readonly Opcode[] _varOpcodes = new Opcode[0x20];
		private readonly Opcode[] _extOpcodes = new Opcode[0x20];

		private readonly Opcode UnknownOpcode = new Opcode { Handler = delegate { Log.Flush(); throw new Exception("Unknown opcode"); }, Name = "UNKNOWN" };

		private bool _outputScreen = true;
        private bool _outputTranscribe = false;
        private bool _outputMemory = false;
		private Stack<ushort> _outputMemoryStack = new Stack<ushort>();

        private const int UNDO_DEPTH = 5;
        private List<MemoryStream> _undoStates = new List<MemoryStream>();

        public ZMachine(IZMachineIO io)
		{
			_io = io;

			InitOpcodes(_0Opcodes);
			InitOpcodes(_1Opcodes);
			InitOpcodes(_2Opcodes);
			InitOpcodes(_varOpcodes);
			InitOpcodes(_extOpcodes);
		}

		private void InitOpcodes(Opcode[] opcodes)
		{
			for(int i = 0; i < opcodes.Length; i++)
				opcodes[i] = UnknownOpcode;
		}

		private void SetupOpcodes()
		{
			_0Opcodes[0x00] = new Opcode { Handler = OP0_RTrue,           Name = "RTRUE" };			// 176
			_0Opcodes[0x01] = new Opcode { Handler = OP0_RFalse,          Name = "RFALSE" };		// 177
			_0Opcodes[0x02] = new Opcode { Handler = OP0_Print,           Name = "PRINT" };			// 178
			_0Opcodes[0x03] = new Opcode { Handler = OP0_PrintRet,        Name = "PRINT_RET" };		// 179
			_0Opcodes[0x04] = new Opcode { Handler = OP0_Nop,             Name = "NOP" };			// 180
			_0Opcodes[0x05] = new Opcode { Handler = OP0_Save,            Name = "SAVE" };          // 181, illegal in V5
            _0Opcodes[0x06] = new Opcode { Handler = OP0_Restore,         Name = "RESTORE" };       // 182, illegal in V5
            _0Opcodes[0x07] = new Opcode { Handler = OP0_Restart,         Name = "RESTART" };		// 183
			_0Opcodes[0x08] = new Opcode { Handler = OP0_RetPopped,       Name = "RET_POPPED" };	// 184
            if (_version <= 4)
                _0Opcodes[0x09] = new Opcode { Handler = OP0_Pop,		  Name = "POP" };			// 185, v 1-4
            else
                _0Opcodes[0x09] = new Opcode { Handler = OP0_Catch,		  Name = "CATCH" };			// 185, v 5-
            _0Opcodes[0x0a] = new Opcode { Handler = OP0_Quit,            Name = "QUIT" };			// 186
			_0Opcodes[0x0b] = new Opcode { Handler = OP0_NewLine,         Name = "NEW_LINE" };		// 187
			_0Opcodes[0x0c] = new Opcode { Handler = OP0_ShowStatus,      Name = "SHOW_STATUS" };   // 188, v 3
																									// "In theory this opcode is illegal in later Versions [>= V4] but an interpreter should treat it as nop,
																									// because Version 5 Release 23 of 'Wishbringer' contains this opcode by accident." -- Standard 1.0
            _0Opcodes[0x0d] = new Opcode { Handler = OP0_Verify,          Name = "VERIFY" };		// 189, v3-
			_0Opcodes[0x0f] = new Opcode { Handler = OP0_Piracy,          Name = "PIRACY" };		// 191, v5-

			_1Opcodes[0x00] = new Opcode { Handler = OP1_Jz,              Name = "JZ" };			// 128
			_1Opcodes[0x01] = new Opcode { Handler = OP1_GetSibling,      Name = "GET_SIBLING" };	// 129
			_1Opcodes[0x02] = new Opcode { Handler = OP1_GetChild,        Name = "GET_CHILD" };		// 130
			_1Opcodes[0x03] = new Opcode { Handler = OP1_GetParent,       Name = "GET_PARENT" };	// 131
			_1Opcodes[0x04] = new Opcode { Handler = OP1_GetPropLen,      Name = "GET_PROP_LEN" };	// 132
			_1Opcodes[0x05] = new Opcode { Handler = OP1_Inc,             Name = "INC" };			// 133
			_1Opcodes[0x06] = new Opcode { Handler = OP1_Dec,             Name = "DEC" };			// 134
			_1Opcodes[0x07] = new Opcode { Handler = OP1_PrintAddr,       Name = "PRINT_ADDR" };	// 135
			_1Opcodes[0x08] = new Opcode { Handler = OP1_Call1S,          Name = "CALL_1S" };		// 136, v 4-
			_1Opcodes[0x09] = new Opcode { Handler = OP1_RemoveObj,       Name = "REMOVE_OBJ" };	// 137
			_1Opcodes[0x0a] = new Opcode { Handler = OP1_PrintObj,        Name = "PRINT_OBJ" };		// 138
			_1Opcodes[0x0b] = new Opcode { Handler = OP1_Ret,             Name = "RET" };			// 139
			_1Opcodes[0x0c] = new Opcode { Handler = OP1_Jump,            Name = "JUMP" };			// 140
			_1Opcodes[0x0d] = new Opcode { Handler = OP1_PrintPAddr,      Name = "PRINT_PADDR" };	// 141
			_1Opcodes[0x0e] = new Opcode { Handler = OP1_Load,            Name = "LOAD" };			// 142
			if(_version <= 4)
				_1Opcodes[0x0f] = new Opcode { Handler = OP1_Not,         Name = "NOT" };			// 143, v 1-4
			else
				_1Opcodes[0x0f] = new Opcode { Handler = OP1_Call1N,      Name = "CALL_1N" };		// 143, v 5-

			_2Opcodes[0x01] = new Opcode { Handler = OP2_Je,              Name = "JE" };			//   1
			_2Opcodes[0x02] = new Opcode { Handler = OP2_Jl,              Name = "JL" };			//   2
			_2Opcodes[0x03] = new Opcode { Handler = OP2_Jg,              Name = "JG" };            //   3
            _2Opcodes[0x04] = new Opcode { Handler = OP2_DecCheck,        Name = "DEC_CHECK" };     //   4
            _2Opcodes[0x05] = new Opcode { Handler = OP2_IncCheck,        Name = "INC_CHECK" };     //   5
            _2Opcodes[0x06] = new Opcode { Handler = OP2_Jin,             Name = "JIN" };           //   6
            _2Opcodes[0x07] = new Opcode { Handler = OP2_Test,            Name = "TEST" };          //   7
            _2Opcodes[0x08] = new Opcode { Handler = OP2_Or,              Name = "OR" };            //   8
            _2Opcodes[0x09] = new Opcode { Handler = OP2_And,             Name = "AND" };           //   9
            _2Opcodes[0x0a] = new Opcode { Handler = OP2_TestAttribute,   Name = "TEST_ATTR" };     //  10
            _2Opcodes[0x0b] = new Opcode { Handler = OP2_SetAttribute,    Name = "SET_ATTR" };      //  11
            _2Opcodes[0x0c] = new Opcode { Handler = OP2_ClearAttribute,  Name = "CLEAR_ATTR" };    //  12
            _2Opcodes[0x0d] = new Opcode { Handler = OP2_Store,           Name = "STORE" };			//  13
			_2Opcodes[0x0e] = new Opcode { Handler = OP2_InsertObj,       Name = "INSERT_OBJ" };	//  14
			_2Opcodes[0x0f] = new Opcode { Handler = OP2_LoadW,           Name = "LOADW" };			//  15
			_2Opcodes[0x10] = new Opcode { Handler = OP2_LoadB,           Name = "LOADB" };			//  16
			_2Opcodes[0x11] = new Opcode { Handler = OP2_GetProp,         Name = "GET_PROP" };		//  17
			_2Opcodes[0x12] = new Opcode { Handler = OP2_GetPropAddr,     Name = "GET_PROP_ADDR" }; //  18
			_2Opcodes[0x13] = new Opcode { Handler = OP2_GetNextProp,     Name = "GET_NEXT_PROP" };	//  19
			_2Opcodes[0x14] = new Opcode { Handler = OP2_Add,             Name = "ADD" };			//  20
			_2Opcodes[0x15] = new Opcode { Handler = OP2_Sub,             Name = "SUB" };			//  21
			_2Opcodes[0x16] = new Opcode { Handler = OP2_Mul,             Name = "MUL" };			//  22
			_2Opcodes[0x17] = new Opcode { Handler = OP2_Div,             Name = "DIV" };			//  23
			_2Opcodes[0x18] = new Opcode { Handler = OP2_Mod,             Name = "MOD" };			//  24
			_2Opcodes[0x19] = new Opcode { Handler = OP2_Call2S,          Name = "CALL_2S" };		//  25, v 4-
			_2Opcodes[0x1a] = new Opcode { Handler = OP2_Call2N,          Name = "CALL_2N" };		//  26, v 5-
			_2Opcodes[0x1b] = new Opcode { Handler = OP2_SetColor,        Name = "SET_COLOR" };     //  27, v 5-
            _2Opcodes[0x1c] = new Opcode { Handler = OP2_Throw,		      Name = "THROW" };         //  28, v 5-

            _varOpcodes[0x00] = new Opcode { Handler = VAR_Call,          Name = "CALL(_VS)" };			// 224, v 1-3 (CALL), v 4- (CALL_VS)
			_varOpcodes[0x01] = new Opcode { Handler = VAR_StoreW,        Name = "STOREW" };			// 225
			_varOpcodes[0x02] = new Opcode { Handler = VAR_StoreB,        Name = "STOREB" };			// 226
			_varOpcodes[0x03] = new Opcode { Handler = VAR_PutProp,       Name = "PUT_PROP" };			// 227
			_varOpcodes[0x04] = new Opcode { Handler = VAR_Read,          Name = "READ" };				// 228, v 1-4 (SREAD), v 5- (AREAD)
			_varOpcodes[0x05] = new Opcode { Handler = VAR_PrintChar,     Name = "PRINT_CHAR" };		// 229
			_varOpcodes[0x06] = new Opcode { Handler = VAR_PrintNum,      Name = "PRINT_NUM" };			// 230
			_varOpcodes[0x07] = new Opcode { Handler = VAR_Random,        Name = "RANDOM" };			// 231
			_varOpcodes[0x08] = new Opcode { Handler = VAR_Push,          Name = "PUSH" };				// 232
			_varOpcodes[0x09] = new Opcode { Handler = VAR_Pull,          Name = "PULL" };				// 233
			_varOpcodes[0x0a] = new Opcode { Handler = VAR_SplitWindow,   Name = "SPLIT_WINDOW" };		// 234, v 3-
			_varOpcodes[0x0b] = new Opcode { Handler = VAR_SetWindow,     Name = "SET_WINDOW" };		// 235, v 3-
			_varOpcodes[0x0c] = new Opcode { Handler = VAR_CallVS2,       Name = "CALL_VS2" };			// 236, v 4-
			_varOpcodes[0x0d] = new Opcode { Handler = VAR_EraseWindow,   Name = "ERASE_WINDOW" };		// 237, v 4-
            _varOpcodes[0x0e] = new Opcode { Handler = VAR_EraseLine,	  Name = "ERASE_LINE" };		// 238, v 4-
            _varOpcodes[0x0f] = new Opcode { Handler = VAR_SetCursor,     Name = "SET_CURSOR" };		// 239, v 4-
            _varOpcodes[0x10] = new Opcode { Handler = VAR_GetCursor,     Name = "GET_CURSOR" };		// 240, v 4-
            _varOpcodes[0x11] = new Opcode { Handler = VAR_SetTextStyle,  Name = "SET_TEXT_STYLE" };	// 241, v 4-
            _varOpcodes[0x12] = new Opcode { Handler = VAR_BufferMode,    Name = "BUFFER_MODE" };		// 242, v 4-
            _varOpcodes[0x13] = new Opcode { Handler = VAR_OutputStream,  Name = "OUTPUT_STREAM" };		// 243, v 3-
            _varOpcodes[0x14] = new Opcode { Handler = VAR_InputStream,   Name = "INPUT_STREAM" };		// 244, v 3-
            _varOpcodes[0x15] = new Opcode { Handler = VAR_SoundEffect,   Name = "SOUND_EFFECT" };		// 245, v 3-
            _varOpcodes[0x16] = new Opcode { Handler = VAR_ReadChar,      Name = "READ_CHAR" };			// 246, v 4-
			_varOpcodes[0x17] = new Opcode { Handler = VAR_ScanTable,     Name = "SCAN_TABLE" };		// 247, v 4-
			_varOpcodes[0x18] = new Opcode { Handler = VAR_Not,			  Name = "NOT" };				// 248, v 5-
			_varOpcodes[0x19] = new Opcode { Handler = VAR_CallVN,        Name = "CALL_VN" };			// 249, v 5-
			_varOpcodes[0x1a] = new Opcode { Handler = VAR_CallVN2,       Name = "CALL_VN2" };		    // 250, v 5-
            _varOpcodes[0x1b] = new Opcode { Handler = VAR_Tokenise,      Name = "TOKENIZE" };			// 251, v 5-
            _varOpcodes[0x1c] = new Opcode { Handler = VAR_EncodeText,    Name = "ENCODE_TEXT" };		// 252, v 5-
            _varOpcodes[0x1d] = new Opcode { Handler = VAR_CopyTable,     Name = "COPY_TABLE" };		// 253, v 5-
            _varOpcodes[0x1e] = new Opcode { Handler = VAR_PrintTable,    Name = "PRINT_TABLE" };		// 254, v 5-
			_varOpcodes[0x1f] = new Opcode { Handler = VAR_CheckArgCount, Name = "CHECK_ARG_COUNT" };	// 255, v 5-

			_extOpcodes[0x00] = new Opcode { Handler = EXT_Save,          Name = "SAVE" };				//   0, v 5-
			_extOpcodes[0x01] = new Opcode { Handler = EXT_Restore,       Name = "RESTORE" };           //   1, v 5-
            _extOpcodes[0x02] = new Opcode { Handler = EXT_LogShift,      Name = "LOG_SHIFT" };         //   2, v 5-
            _extOpcodes[0x03] = new Opcode { Handler = EXT_ArtShift,      Name = "ART_SHIFT" };         //   3, v 5-
            _extOpcodes[0x04] = new Opcode { Handler = EXT_SetFont,       Name = "SET_FONT" };          //   4, v 5-
                                                                                                    // EXT:5 to EXT:8 are only in V6
            _extOpcodes[0x09] = new Opcode { Handler = EXT_SaveUndo,	  Name = "SAVE_UNDO" };         //   9, v 5-
            _extOpcodes[0x0a] = new Opcode { Handler = EXT_RestoreUndo,   Name = "RESTORE_UNDO" };      //  10, v 5-
            _extOpcodes[0x0b] = new Opcode { Handler = EXT_PrintUnicode,  Name = "PRINT_UNICODE" };     //  11, v 5-
            _extOpcodes[0x0c] = new Opcode { Handler = EXT_CheckUnicode,  Name = "CHECK_UNICODE" };     //  12, v 5-
                                                                                                    // EXT:13, EXT:16 to EXT:29 are only in V6
        }

        // default Unicode translations (S 3.8.5.3)
        private static readonly char[] _latin1Extra =
        {
            '\u00e4', '\u00f6', '\u00fc', '\u00c4', '\u00d6', '\u00dc', '\u00df', '\u00bb', '\u00ab', '\u00eb', // 155
            '\u00ef', '\u00ff', '\u00cb', '\u00cf', '\u00e1', '\u00e9', '\u00ed', '\u00f3', '\u00fa', '\u00fd', // 165
            '\u00c1', '\u00c9', '\u00cd', '\u00d3', '\u00da', '\u00dd', '\u00e0', '\u00e8', '\u00ec', '\u00f2', // 175
            '\u00f9', '\u00c0', '\u00c8', '\u00cc', '\u00d2', '\u00d9', '\u00e2', '\u00ea', '\u00ee', '\u00f4', // 185
            '\u00fb', '\u00c2', '\u00ca', '\u00ce', '\u00d4', '\u00db', '\u00e5', '\u00c5', '\u00f8', '\u00d8', // 195
            '\u00e3', '\u00f1', '\u00f5', '\u00c3', '\u00d1', '\u00d5', '\u00e6', '\u00c6', '\u00e7', '\u00c7', // 205
            '\u00fe', '\u00f0', '\u00de', '\u00d0', '\u00a3', '\u0153', '\u0152', '\u00a1', '\u00bf'            // 215
        };

        // ********************************************************************
        // *****             Opcodes with no parameters (0OP)             *****
        // ********************************************************************

        private void OP0_RTrue(List<ushort> args)
		{
            // Op: 176
            ZStackFrame sf = _stack.Pop();
            if (sf.StoreResult)
            {
                byte dest = (byte)sf.StoreVariable;
                StoreWordInVariable(dest, 1);
            }
        }

        private void OP0_RFalse(List<ushort> args)
        {
            // Op: 177
            ZStackFrame sf = _stack.Pop();
            if (sf.StoreResult)
            {
                byte dest = (byte)sf.StoreVariable;
                StoreWordInVariable(dest, 0);
            }
        }

        private void OP0_Print(List<ushort> args)
        {
            // Op: 178
            List<byte> chars = GetZsciiChars(_stack.Peek().PC);
            _stack.Peek().PC += (ushort)(chars.Count / 3 * 2);
            string s = DecodeZsciiChars(chars);
            PrintString(s);
            Log.Write($"[{s}]");
        }

        private void OP0_PrintRet(List<ushort> args)
        {
            // Op: 179
            List<byte> chars = GetZsciiChars(_stack.Peek().PC);
            _stack.Peek().PC += (ushort)(chars.Count / 3 * 2);
            string s = DecodeZsciiChars(chars);
            PrintString(s + Environment.NewLine);
            Log.Write($"[{s}]");
            OP0_RTrue(null);
        }

        private void OP0_Nop(List<ushort> args)
        {
            // Op: 180
            // Ignore
        }

        private void OP0_Save(List<ushort> args)
        {
            // Op: 181
            Stream s = QuetzalSave();
            bool val = _io.Save(s);

            if (_version < 5)
                Branch(val);
            else
            {
                byte dest = _memory[_stack.Peek().PC++];
                StoreWordInVariable(dest, (ushort)(val ? 1 : 0));
            }
        }

        private void OP0_Restore(List<ushort> args)
        {
            // Op: 182
            Stream stream = _io.Restore();
            if (stream != null)
                QuetzalRestore(stream);

            if (_version < 5)
                Branch(stream != null);
            else
            {
                byte dest = _memory[_stack.Peek().PC++];
                StoreWordInVariable(dest, (ushort)(stream != null ? 1 : 0));
            }
        }

        private void OP0_Restart(List<ushort> args)
        {
            // Op: 183
            LoadFile(_file);
        }

        private void OP0_RetPopped(List<ushort> args)
        {
            // Op: 184
            ushort val = _stack.Peek().RoutineStack.Pop();
            ZStackFrame sf = _stack.Pop();
            if (sf.StoreResult)
            {
                byte dest = (byte)sf.StoreVariable;
                StoreWordInVariable(dest, val);
            }
        }

        private void OP0_Pop(List<ushort> args)
        {
            // Op: 185, version 1-4
            if (_stack.Peek().RoutineStack.Count > 0)
                _stack.Peek().RoutineStack.Pop();
            else
                _stack.Pop();
        }

        private void OP0_Catch(List<ushort> args)
        {
            // Op: 185, version 5-
            byte dest = _memory[_stack.Peek().PC++];
            StoreWordInVariable(dest, (ushort)_stack.Count);
        }

        private void OP0_Quit(List<ushort> args)
        {
            // Op: 186
            _running = false;
            _io.Quit();
        }

        private void OP0_NewLine(List<ushort> args)
        {
            // Op: 187
            PrintString(Environment.NewLine);
        }

        private void OP0_ShowStatus(List<ushort> args)
        {
            // Op: 188
            // "In theory this opcode is illegal in later Versions [>= V4] but an interpreter should treat it as nop,
            // because Version 5 Release 23 of 'Wishbringer' contains this opcode by accident." -- Standard 1.0

            if (_version < 4)
            {
                string location = GetObjectName(GetWord(_globals));
                ushort score = GetWord((ushort)(_globals + 2));
                ushort turns = GetWord((ushort)(_globals + 4));
                bool useTime = false;

                if (_version == 3) useTime = ((_memory[0x01] & 0x02) == 0x02);

                _io.ShowStatus(location, score, turns, useTime);
            }
        }

        private void OP0_Verify(List<ushort> args)
        {
            // Op: 189
            Branch(CalculateChecksum(_memoryOriginal) == GetWord(ChecksumOffset));
        }

        private void OP0_Piracy(List<ushort> args)
        {
            // Op: 191
            //  Interpreters are asked to be gullible and to unconditionally branch.
            Branch(true);
        }

        // ********************************************************************
        // *****             Opcodes with one parameter (1OP)             *****
        // ********************************************************************

        private void OP1_Jz(List<ushort> args)
        {
            // Op: 128
            Branch(args[0] == 0);
        }

        private void OP1_GetSibling(List<ushort> args)
        {
            // Op: 129
            Log.Write($"[{GetObjectName(args[0])}] ");

            ushort addr = GetObjectAddress(args[0]);
            ushort sibling = GetObjectNumber((ushort)(addr + SiblingOffset));

            Log.Write($"[{GetObjectName(sibling)}] ");

            byte dest = _memory[_stack.Peek().PC++];

            if (_version <= 3)
                StoreByteInVariable(dest, (byte)sibling);
            else
                StoreWordInVariable(dest, sibling);

            Branch(sibling != 0);
        }

        private void OP1_GetChild(List<ushort> args)
        {
            // Op: 130
            Log.Write($"[{GetObjectName(args[0])}] ");

            ushort addr = GetObjectAddress(args[0]);
            ushort child = GetObjectNumber((ushort)(addr + ChildOffset));

            Log.Write($"[{GetObjectName(child)}] ");

            byte dest = _memory[_stack.Peek().PC++];

            if (_version <= 3)
                StoreByteInVariable(dest, (byte)child);
            else
                StoreWordInVariable(dest, child);

            Branch(child != 0);
        }

        private void OP1_GetParent(List<ushort> args)
        {
            // Op: 131
            Log.Write($"[{GetObjectName(args[0])}] ");

            ushort addr = GetObjectAddress(args[0]);
            ushort parent = GetObjectNumber((ushort)(addr + ParentOffset));

            Log.Write($"[{GetObjectName(parent)}] ");

            byte dest = _memory[_stack.Peek().PC++];

            if (_version <= 3)
                StoreByteInVariable(dest, (byte)parent);
            else
                StoreWordInVariable(dest, parent);
        }

        private void OP1_GetPropLen(List<ushort> args)
        {
            // Op: 132
            byte len = 0;
            byte dest = _memory[_stack.Peek().PC++];
            if (args[0] > 0)
            {
                byte propInfo = _memory[args[0] - 1];
                if (_version > 3 && (propInfo & 0x80) == 0x80)
                {
                    len = (byte)(_memory[args[0] - 1] & 0x3f);
                    if (len == 0) len = 64;
                }
                else
                    len = (byte)((propInfo >> (_version <= 3 ? 5 : 6)) + 1);
            }

            StoreByteInVariable(dest, len);
        }

        private void OP1_Inc(List<ushort> args)
        {
            // Op: 133
            short val = (short)(GetVariable((byte)args[0]) + 1);
            StoreWordInVariable((byte)args[0], (ushort)val);
        }

        private void OP1_Dec(List<ushort> args)
        {
            // Op: 134
            short val = (short)(GetVariable((byte)args[0]) - 1);
            StoreWordInVariable((byte)args[0], (ushort)val);
        }

        private void OP1_PrintAddr(List<ushort> args)
        {
            // Op: 135
            List<byte> chars = GetZsciiChars(args[0]);
            string s = DecodeZsciiChars(chars);
            PrintString(s);
            Log.Write($"[{s}]");
        }

        private void OP1_Call1S(List<ushort> args)
        {
            // Op: 136
            Call(args, true);
        }

        private void OP1_RemoveObj(List<ushort> args)
        {
            // Op: 137
            if (args[0] == 0)
                return;

            Log.Write($"[{GetObjectName(args[0])}] ");
            ushort objAddr = GetObjectAddress(args[0]);
            ushort parent = GetObjectNumber((ushort)(objAddr + ParentOffset));
            ushort parentAddr = GetObjectAddress(parent);
            ushort firstSibling = GetObjectNumber((ushort)(parentAddr + ChildOffset));
            ushort sibling = GetObjectNumber((ushort)(objAddr + SiblingOffset));

            // if object is the first child of parent, set first child of
            // parent to the sibling of the object
            if (firstSibling == args[0])
                SetObjectNumber((ushort)(parentAddr + ChildOffset), sibling);
            else if (firstSibling != 0)
            {
                ushort addr = GetObjectAddress(firstSibling);
                ushort nextSibling = GetObjectNumber((ushort)(addr + SiblingOffset));

                // while sibling of parent's child has siblings
                while (nextSibling != 0)
                {
                    // if object is the next of the current object
                    if (nextSibling == args[0])
                    {
                        // unlink object from sibling chain
                        SetObjectNumber((ushort)(addr + SiblingOffset), sibling);
                        break;
                    }

                    addr = GetObjectAddress(nextSibling);
                    nextSibling = GetObjectNumber((ushort)(addr + SiblingOffset));
                }
            }

            // set the object's parent and sibling to nothing
            SetObjectNumber((ushort)(objAddr + ParentOffset), 0);
            SetObjectNumber((ushort)(objAddr + SiblingOffset), 0);
        }

        private void OP1_PrintObj(List<ushort> args)
        {
            // Op: 138
            ushort addr = GetPropertyHeaderAddress(args[0]);
            var chars = GetZsciiChars((ushort)(addr + 1));
            string s = DecodeZsciiChars(chars);
            PrintString(s);
            Log.Write($"[{s}]");
        }

        private void OP1_Ret(List<ushort> args)
        {
            // Op: 139
            ZStackFrame sf = _stack.Pop();
            if (sf.StoreResult)
            {
                byte dest = (byte)sf.StoreVariable;
                StoreWordInVariable(dest, args[0]);
            }
        }

        private void OP1_Jump(List<ushort> args)
        {
            // Op: 140
            _stack.Peek().PC = (uint)(_stack.Peek().PC + (short)(args[0] - 2));
            Log.Write($"-> {_stack.Peek().PC:X5}");
        }

        private void OP1_PrintPAddr(List<ushort> args)
        {
            // Op: 141
            List<byte> chars = GetZsciiChars(GetPackedAddress(args[0], false));
            string s = DecodeZsciiChars(chars);
            PrintString(s);
            Log.Write($"[{s}]");
        }

        private void OP1_Load(List<ushort> args)
        {
            // Op: 142
            byte dest = _memory[_stack.Peek().PC++];
            ushort val = GetVariable((byte)args[0], false);
            StoreByteInVariable(dest, (byte)val);
        }

        private void OP1_Not(List<ushort> args)
        {
            // Op: 143, version 1-4
            byte dest = _memory[_stack.Peek().PC++];
            StoreWordInVariable(dest, (ushort)~args[0]);
        }

        private void OP1_Call1N(List<ushort> args)
        {
            // Op: 143, version 5-
            Call(args, false);
        }

        // ********************************************************************
        // *****             Opcodes with two parameters (2OP)            *****
        // ********************************************************************

        private void OP2_Je(List<ushort> args)
        {
            // Op: 1
            bool equal = false;
            for (int i = 1; i < args.Count; i++)
            {
                if (args[0] == args[i])
                {
                    equal = true;
                    break;
                }
            }

            Branch(equal);
        }

        private void OP2_Jl(List<ushort> args)
        {
            // Op: 2
            Branch((short)args[0] < (short)args[1]);
        }

        private void OP2_Jg(List<ushort> args)
        {
            // Op: 3
            Branch((short)args[0] > (short)args[1]);
        }

        private void OP2_DecCheck(List<ushort> args)
        {
            // Op: 4
            short val = (short)GetVariable((byte)args[0]);
            val--;
            StoreWordInVariable((byte)args[0], (ushort)val);
            Branch(val < (short)args[1]);
        }

        private void OP2_IncCheck(List<ushort> args)
        {
            // Op: 5
            short val = (short)GetVariable((byte)args[0]);
            val++;
            StoreWordInVariable((byte)args[0], (ushort)val);
            Branch(val > (short)args[1]);
        }

        private void OP2_Jin(List<ushort> args)
        {
            // Op: 6
            Log.Write($"C[{GetObjectName(args[0])}] P[{GetObjectName(args[1])}] ");

            ushort addr = GetObjectAddress(args[0]);
            ushort parent = GetObjectNumber((ushort)(addr + ParentOffset));
            Branch(parent == args[1]);
        }

        private void OP2_Test(List<ushort> args)
        {
            // Op: 7
            Branch((args[0] & args[1]) == args[1]);
        }

        private void OP2_Or(List<ushort> args)
        {
            // Op: 8
            ushort or = (ushort)(args[0] | args[1]);
            byte dest = _memory[_stack.Peek().PC++];
            StoreWordInVariable(dest, or);
        }

        private void OP2_And(List<ushort> args)
        {
            // Op: 9
            ushort and = (ushort)(args[0] & args[1]);
            byte dest = _memory[_stack.Peek().PC++];
            StoreWordInVariable(dest, and);
        }

        private void OP2_TestAttribute(List<ushort> args)
        {
            // Op: 10
            Log.Write($"[{GetObjectName(args[0])}] ");
            PrintObjectInfo(args[0], false);

            ushort objectAddr = GetObjectAddress(args[0]);
            ulong attributes;
            ulong flag;

            if (_version <= 3)
            {
                attributes = GetUint(objectAddr);
                flag = 0x80000000 >> args[1];
            }
            else
            {
                attributes = (ulong)GetUint(objectAddr) << 16 | GetWord((uint)(objectAddr + 4));
                flag = (ulong)(0x800000000000 >> args[1]);
            }

            bool branch = (flag & attributes) == flag;
            Branch(branch);
        }

        private void OP2_SetAttribute(List<ushort> args)
        {
            // Op: 11
            if (args[0] == 0)
                return;

            Log.Write($"[{GetObjectName(args[0])}] ");

            ushort objectAddr = GetObjectAddress(args[0]);
            ulong attributes;
            ulong flag;

            if (_version <= 3)
            {
                attributes = GetUint(objectAddr);
                flag = 0x80000000 >> args[1];
                attributes |= flag;
                StoreUint(objectAddr, (uint)attributes);
            }
            else
            {
                attributes = (ulong)GetUint(objectAddr) << 16 | GetWord((uint)(objectAddr + 4));
                flag = (ulong)(0x800000000000 >> args[1]);
                attributes |= flag;
                StoreUint(objectAddr, (uint)(attributes >> 16));
                StoreWord((ushort)(objectAddr + 4), (ushort)attributes);
            }
        }

        private void OP2_ClearAttribute(List<ushort> args)
        {
            // Op: 12
            Log.Write($"[{GetObjectName(args[0])}] ");

            ushort objectAddr = GetObjectAddress(args[0]);
            ulong attributes;
            ulong flag;

            if (_version <= 3)
            {
                attributes = GetUint(objectAddr);
                flag = 0x80000000 >> args[1];
                attributes &= ~flag;
                StoreUint(objectAddr, (uint)attributes);
            }
            else
            {
                attributes = (ulong)GetUint(objectAddr) << 16 | GetWord((uint)(objectAddr + 4));
                flag = (ulong)(0x800000000000 >> args[1]);
                attributes &= ~flag;
                StoreUint(objectAddr, (uint)(attributes >> 16));                        // HÅS: Parenthesis
                StoreWord((ushort)(objectAddr + 4), (ushort)attributes);
            }
        }

        private void OP2_Store(List<ushort> args)
        {
            // Op: 13
            StoreWordInVariable((byte)args[0], args[1], false);
        }

        private void OP2_InsertObj(List<ushort> args)
        {
            // Op: 14
            if (args[0] == 0 || args[1] == 0) return;

            Log.Write($"[{GetObjectName(args[0])}] [{GetObjectName(args[1])}] ");

            ushort obj1 = args[0];
            ushort obj2 = args[1];

            ushort obj1Addr = GetObjectAddress(args[0]);
            ushort obj2Addr = GetObjectAddress(args[1]);

            ushort parent1 = GetObjectNumber((ushort)(obj1Addr + ParentOffset));
            ushort child2 = GetObjectNumber((ushort)(obj2Addr + ChildOffset));

            if (parent1 == obj2 && child2 == obj1) return;

            List<ushort> args2 = new List<ushort>();
            args2.Add(obj1);
            OP1_RemoveObj(args2);

            // set obj1's parent to obj2
            SetObjectNumber((ushort)(obj1Addr + ParentOffset), obj2);

            // set obj2's child to obj1
            SetObjectNumber((ushort)(obj2Addr + ChildOffset), obj1);

            // set obj1's next to obj2's child
            SetObjectNumber((ushort)(obj1Addr + SiblingOffset), child2);
        }

        private void OP2_LoadW(List<ushort> args)
        {
            // Op: 15
            ushort addr = (ushort)(args[0] + 2 * args[1]);
            ushort word = GetWord(addr);
            byte dest = _memory[_stack.Peek().PC++];
            StoreWordInVariable(dest, word);
        }

        private void OP2_LoadB(List<ushort> args)
        {
            // Op: 16
            ushort addr = (ushort)(args[0] + args[1]);
            byte b = _memory[addr];
            byte dest = _memory[_stack.Peek().PC++];
            StoreByteInVariable(dest, b);
        }

        private void OP2_GetProp(List<ushort> args)
        {
            // Op: 17
            Log.Write($"[{GetObjectName(args[0])}] ");

            byte dest = _memory[_stack.Peek().PC++];
            ushort val = 0;

            ushort addr = GetPropertyAddress(args[0], (byte)args[1]);
            if (addr > 0)
            {
                byte propInfo = _memory[addr++];
                byte len;

                if (_version > 3 && (propInfo & 0x80) == 0x80)
                    len = (byte)(_memory[addr++] & 0x3f);
                else
                    len = (byte)((propInfo >> (_version <= 3 ? 5 : 6)) + 1);

                for (int i = 0; i < len; i++)
                    val |= (ushort)(_memory[addr + i] << (len - 1 - i) * 8);
            }
            else
                val = GetWord((ushort)(_objectTable + (args[1] - 1) * 2));

            StoreWordInVariable(dest, val);
        }

        private void OP2_GetPropAddr(List<ushort> args)
        {
            // Op: 18
            Log.Write($"[{GetObjectName(args[0])}] ");

            byte dest = _memory[_stack.Peek().PC++];
            ushort addr = GetPropertyAddress(args[0], (byte)args[1]);

            if (addr > 0)
            {
                byte propInfo = _memory[addr];      // HÅS: addr+1

                if (_version > 3 && (propInfo & 0x80) == 0x80)
                    addr += 2;
                else
                    addr += 1;
            }

            StoreWordInVariable(dest, addr);
        }

        private void OP2_GetNextProp(List<ushort> args)
        {
            // Op: 19
            Log.Write($"[{GetObjectName(args[0])}] ");

            bool next = false;

            byte dest = _memory[_stack.Peek().PC++];
            if (args[1] == 0)
                next = true;

            ushort propHeaderAddr = GetPropertyHeaderAddress(args[0]);
            byte size = _memory[propHeaderAddr];
            propHeaderAddr += (ushort)(size * 2 + 1);

            while (_memory[propHeaderAddr] != 0x00)
            {
                byte propInfo = _memory[propHeaderAddr];
                byte len;
                if (_version > 3 && (propInfo & 0x80) == 0x80)
                {
                    len = (byte)(_memory[++propHeaderAddr] & 0x3f);
                    if (len == 0)
                        len = 64;
                }
                else
                    len = (byte)((propInfo >> (_version <= 3 ? 5 : 6)) + 1);
                byte propNum = (byte)(propInfo & (_version <= 3 ? 0x1f : 0x3f));

                if (next)
                {
                    StoreByteInVariable(dest, propNum);
                    return;
                }

                if (propNum == args[1])
                    next = true;

                propHeaderAddr += (ushort)(len + 1);
            }

            StoreByteInVariable(dest, 0);
        }

        private void OP2_Add(List<ushort> args)
        {
            // Op: 20
            short val = (short)(args[0] + args[1]);
            byte dest = _memory[_stack.Peek().PC++];
            StoreWordInVariable(dest, (ushort)val);
        }

        private void OP2_Sub(List<ushort> args)
        {
            // Op: 21
            short val = (short)(args[0] - args[1]);
            byte dest = _memory[_stack.Peek().PC++];
            StoreWordInVariable(dest, (ushort)val);
        }

        private void OP2_Mul(List<ushort> args)
        {
            // Op: 22
            short val = (short)(args[0] * args[1]);
            byte dest = _memory[_stack.Peek().PC++];
            StoreWordInVariable(dest, (ushort)val);
        }

        private void OP2_Div(List<ushort> args)
        {
            // Op: 23
            byte dest = _memory[_stack.Peek().PC++];

            if (args[1] == 0)
                return;

            short val = (short)((short)args[0] / (short)args[1]);
            StoreWordInVariable(dest, (ushort)val);
        }

        private void OP2_Mod(List<ushort> args)
        {
            // Op: 24
            short val = (short)((short)args[0] % (short)args[1]);
            byte dest = _memory[_stack.Peek().PC++];
            StoreWordInVariable(dest, (ushort)val);
        }

        private void OP2_Call2S(List<ushort> args)
        {
            // Op: 25
            Call(args, true);
        }

        private void OP2_Call2N(List<ushort> args)
        {
            // Op: 26
            Call(args, false);
        }

        private void OP2_SetColor(List<ushort> args)
        {
            // Op: 27
            _io.SetColor((ZColor)args[0], (ZColor)args[1]);
        }

        private void OP2_Throw(List<ushort> args)
        {
            // Op: 28
            while (args[1] < _stack.Count()) _stack.Pop();

            OP1_Ret(new List<ushort> { args[0] });
        }

        // ********************************************************************
        // *****     Opcodes with varibale number of parameters (VAR)     *****
        // ********************************************************************

        private void VAR_Call(List<ushort> args)
        {
            // Op: 224
            Call(args, true);
        }

        private void VAR_StoreW(List<ushort> args)
        {
            // Op: 225
            ushort addr = (ushort)(args[0] + 2 * args[1]);
            StoreWord(addr, args[2]);
        }

        private void VAR_StoreB(List<ushort> args)
        {
            // Op: 226
            ushort addr = (ushort)(args[0] + args[1]);
            _memory[addr] = (byte)args[2];
        }

        private void VAR_PutProp(List<ushort> args)
        {
            // Op: 227
            Log.Write($"[{GetObjectName(args[0])}] ");

            ushort prop = GetPropertyHeaderAddress(args[0]);
            byte size = _memory[prop];
            prop += (ushort)(size * 2 + 1);

            while (_memory[prop] != 0x00)
            {
                byte propInfo = _memory[prop++];
                byte len;
                if (_version > 3 && (propInfo & 0x80) == 0x80)
                {
                    len = (byte)(_memory[prop++] & 0x3f);
                    if (len == 0)
                        len = 64;
                }
                else
                    len = (byte)((propInfo >> (_version <= 3 ? 5 : 6)) + 1);
                byte propNum = (byte)(propInfo & (_version <= 3 ? 0x1f : 0x3f));
                if (propNum == args[1])
                {
                    if (len == 1)
                        _memory[prop + 1] = (byte)args[2];
                    else
                        StoreWord(prop, args[2]);

                    break;
                }
                prop += len;
            }
        }

        private void VAR_Read(List<ushort> args)
        {
            // Op: 228
            _readTextAddr = args[0];
            _readParseAddr = args[1];

            if (_version < 4) OP0_ShowStatus(null);
            if (_terminateOnInput)
                _running = false;
            else
            {
                byte max = _memory[_readTextAddr];
                string input = _io.Read(max);
                FinishRead(input);
            }
        }

        private void VAR_PrintChar(List<ushort> args)
        {
            // Op: 229
            string s = ZsciiToChar((byte)args[0]).ToString();
            PrintString(s);
            Log.Write($"[{s}]");
        }

        private void VAR_PrintNum(List<ushort> args)
        {
            // Op: 230
            string s = args[0].ToString();
            PrintString(s);
            Log.Write($"[{s}]");
        }

        private void VAR_Random(List<ushort> args)
        {
            // Op: 231
            ushort val = 0;

            if ((short)args[0] <= 0)
                _random = new Random(-args[0]);
            else
                val = (ushort)(_random.Next(0, args[0]) + 1);

            byte dest = _memory[_stack.Peek().PC++];
            StoreWordInVariable(dest, val);
        }

        private void VAR_Push(List<ushort> args)
        {
            // Op: 232
            _stack.Peek().RoutineStack.Push(args[0]);
        }

        private void VAR_Pull(List<ushort> args)
        {
            // Op: 233
            ushort val = _stack.Peek().RoutineStack.Pop();
            StoreWordInVariable((byte)args[0], val, false);
        }

        private void VAR_SplitWindow(List<ushort> args)
        {
            // Op: 234
            _io.SplitWindow(args[0]);

            if (_version == 3) _io.EraseWindow(1);	// Erase the upper window in V3 only
        }

        private void VAR_SetWindow(List<ushort> args)
        {
            // Op: 235
            _io.SetWindow(args[0]);
        }

        private void VAR_CallVS2(List<ushort> args)
        {
            // Op: 236
            Call(args, true);
        }

        private void VAR_EraseWindow(List<ushort> args)
        {
            // Op: 237
            _io.EraseWindow(args[0]);
        }

        private void VAR_EraseLine(List<ushort> args)
        {
            // Op: 238
            // HÅS: ToDo
            throw new NotImplementedException();
        }

        private void VAR_SetCursor(List<ushort> args)
        {
            // Op: 239
            if (args.Count > 2) _io.SetWindow(args[2]);
            _io.SetCursor(args[0], args[1]);
        }

        private void VAR_GetCursor(List<ushort> args)
        {
            // Op: 240
            // HÅS: ToDo
            throw new NotImplementedException();
        }

        private void VAR_SetTextStyle(List<ushort> args)
        {
            // Op: 241
            _io.SetTextStyle((TextStyle)args[0]);
        }

        private void VAR_BufferMode(List<ushort> args)
        {
            // Op: 242
            _io.BufferMode(args[0] == 1);
        }

        private void VAR_OutputStream(List<ushort> args)
        {
            // Op: 243
            // 0    do nothing
            // 1/-1 screen output on/off
            // 2/-2 transcribing on/off
            // 3/-3 print to memory on/off (push/pop)
            // 4/-4 TODO
            switch (args[0])
            {
                case 0x0001:
                    _outputScreen = true;
                    break;
                case 0x0002:
                    _outputTranscribe = true;
                    break;
                case 0x0003:
                    _outputMemory = true;
                    _outputMemoryStack.Push(args[1]);
                    StoreWord(args[1], (ushort)0);
                    break;
                case 0xFFFF:  // -1
                    _outputScreen = false;
                    break;
                case 0xFFFE:  // -2
                    _outputTranscribe = false;
                    break;
                case 0xFFFD:  // -3
                    if (_outputMemoryStack.Count > 0)
                        _outputMemoryStack.Pop();
                    if (_outputMemoryStack.Count == 0)
                        _outputMemory = false;
                    break;
            }
        }

        private void VAR_InputStream(List<ushort> args)
        {
            // Op: 244
            // HÅS: ToDo
            throw new NotImplementedException();
        }
 
        private void VAR_SoundEffect(List<ushort> args)
        {
            // Op: 245
            // TODO - the rest of the params
            _io.SoundEffect(args[0]);
            //throw new NotImplementedException();
        }

        private void VAR_ReadChar(List<ushort> args)
        {
            // Op: 246
            ushort time = (args.Count > 1) ? args[1] : (ushort)0;
            ushort routine = (args.Count > 2) ? args[2] : (ushort)0;

            Task timeout = null;
            if (time > 0) timeout = Task.Delay(time * 100);

            CancellationTokenSource cts = new CancellationTokenSource();
            Task<char> readchar = Task.Run(() => _io.ReadChar(cts.Token));

            char key = '\0';
            while (true)
            {
                if (time == 0) Task.WaitAny(readchar); else Task.WaitAny(timeout, readchar);
                if (time > 0)
                    if (timeout.IsCompleted)
                    {
                        if (routine > 0)
                        {
                            uint currentPC = _stack.Peek().PC;
                            EnterFunction(GetPackedAddress(routine, true), new List<ushort>(), true, 0);
                            Run(false, (int)currentPC);
                            if (_stack.Peek().RoutineStack.Pop() != 0) break;
                        }
                        timeout = Task.Delay(time * 100);
                        continue;
                    }
                if (readchar.IsCompletedSuccessfully)
                {
                    key = readchar.Result;
                    break;
                }
                if (readchar.IsFaulted) break;
            }
            byte dest = _memory[_stack.Peek().PC++];
            StoreByteInVariable(dest, (byte)key);
        }

        private void VAR_ScanTable(List<ushort> args)
        {
            // Op: 247
            byte dest = _memory[_stack.Peek().PC++];
            byte len = 0x02;

            if (args.Count == 4)
                len = (byte)(args[3] & 0x7f);

            for (int i = 0; i < args[2]; i++)
            {
                ushort addr = (ushort)(args[1] + i * len);
                ushort val;

                if (args.Count == 3 || (args[3] & 0x80) == 0x80)
                    val = GetWord(addr);
                else
                    val = _memory[addr];

                if (val == args[0])
                {
                    StoreWordInVariable(dest, addr);
                    Branch(true);
                    return;
                }
            }

            StoreWordInVariable(dest, 0);
            Branch(false);
        }

        private void VAR_Not(List<ushort> args)
        {
            // Op: 248
            OP1_Not(args);
        }

        private void VAR_CallVN(List<ushort> args)
        {
            // Op: 249
            Call(args, false);
        }

        private void VAR_CallVN2(List<ushort> args)
        {
            // Op: 250
            Call(args, false);
        }

        private void VAR_Tokenise(List<ushort> args)
        {
            // Op: 251
            // args[0}: text                  text buffer					
            // args[1]: parse                 parse buffer
            // args[2]: dictionary (optional) 0 (or missing), use game dict; otherwise user dict
            // args[3]: flag (optional)       non-zero, skip unrecognised words in parse buffer

            ushort userDict = 0;
            bool flag = false;

            if (args.Count > 2) userDict = args[2];
            if (args.Count > 3) flag = (args[3] != 0);

            SplitIntoTokens(args[0], args[1], userDict, flag);
        }

        private void VAR_EncodeText(List<ushort> args)
        {
            // Op: 252
            int resolution = (_version < 4) ? 2 : 3;
            ushort[] codedText;

            codedText = EncodeText(args[0], (byte)args[2], (byte)args[1]);

            for (int i = 0; i < resolution; i++)
                StoreWord((ushort)(args[3] + i * resolution), codedText[i]);
        }

        private void VAR_CopyTable(List<ushort> args)
        {
            // Op: 253
            if (args[1] == 0)
            {
                for (int i = 0; i < args[2]; i++)
                    _memory[args[0] + i] = 0;
            }
            else if ((short)args[2] < 0 || args[0] > args[1])
            {
                for (int i = 0; i < Math.Abs((short)args[2]); i++)
                    _memory[args[1] + i] = _memory[args[0] + i];
            }
            else
            {
                for (int i = Math.Abs((short)args[2]) - 1; i >= 0; i--)
                    _memory[args[1] + i] = _memory[args[0] + i];
            }
        }

        private void VAR_PrintTable(List<ushort> args)
        {
            // Op: 254
            // args[0}: zscii-text            address of text to be printed					
            // args[1]: width                 width of rectangular area
            // args[2]: height (optional)     height of rectangular area (default = 1)
            // args[3]: skip (optional)       number of char's to skip between lines (default = 0)

            ushort address = args[0];
            ushort width = args[1];
            ushort height = 1;
            ushort skip = 0;
            string s = "";

            if (args.Count > 2) height = args[2];
            if (args.Count > 3) skip = args[3];

            ushort left = _io.CurrentX;
            ushort top = _io.CurrentY;

            _io.Print(" "); // Force FlushBuffer

            for (int y = 0; y < height; y++)
            {
                StringBuilder sb = new StringBuilder(width);
                _io.SetCursor((ushort)(top + y), left);
                for (int x = 0; x < width; x++)
                {
                    sb.Append(ZsciiToChar(_memory[address + x + y * width]));
                }
                _io.Print(sb.ToString());
                s += sb.ToString();
                address += skip;
            }
            Log.Write($"[{s}]");
        }

        private void VAR_CheckArgCount(List<ushort> args)
        {
            // Op: 255
            Branch(args[0] <= _stack.Peek().ArgumentCount);
        }

        // ********************************************************************
        // *****       Extended opcodes, two bytes per opcode (EXT)       *****
        // ********************************************************************

        private void EXT_Save(List<ushort> args)
        {
            // Op: 190, 0
            OP0_Save(args);
        }

        private void EXT_Restore(List<ushort> args)
        {
            // Op: 190, 1
            OP0_Restore(args);
        }

        private void EXT_LogShift(List<ushort> args)
        {
            // Op: 190, 2
            // kill the sign bit, so make it a ushort
            ushort val = args[0];
            if ((short)args[1] > 0)
                val <<= args[1];
            else if ((short)args[1] < 0)
                val >>= -args[1];

            byte dest = _memory[_stack.Peek().PC++];
            StoreWordInVariable(dest, (ushort)val);
        }

        private void EXT_ArtShift(List<ushort> args)
        {
            // Op: 190, 3
            // keep the sign bit, so make it a short
            short val = (short)args[0];
            if ((short)args[1] > 0)
                val <<= args[1];
            else if ((short)args[1] < 0)
                val >>= -args[1];

            byte dest = _memory[_stack.Peek().PC++];
            StoreWordInVariable(dest, (ushort)val);
        }

        private void EXT_SetFont(List<ushort> args)
        {
            // Op: 190, 4
            // TODO

            byte dest = _memory[_stack.Peek().PC++];
            StoreWordInVariable(dest, 0);
            //throw new NotImplementedException();
        }

        private void EXT_SaveUndo(List<ushort> args)
        {
            // Op: 190, 9
            if (_undoStates.Count == UNDO_DEPTH) _undoStates.RemoveAt(0);
            _undoStates.Add((MemoryStream)SaveState());
            byte dest = _memory[_stack.Peek().PC++];
            StoreByteInVariable(dest, 1);
        }

        private void EXT_RestoreUndo(List<ushort> args)
        {
            // Op: 190, 10
            if (_undoStates.Count > 0)
            {
                RestoreState(_undoStates[_undoStates.Count - 1]);
                _undoStates.RemoveAt(_undoStates.Count - 1);
                byte dest = _memory[_stack.Peek().PC++];
                StoreByteInVariable(dest, 2);
            }
        }

        private void EXT_PrintUnicode(List<ushort> args)
        {
            // Op: 190, 11
            string s = ((char)args[0]).ToString();
            PrintString(s);
            Log.Write($"[{s}]");
        }
 
        private void EXT_CheckUnicode(List<ushort> args)
        {
            // Op: 190, 12
            byte dest = _memory[_stack.Peek().PC++];
            StoreByteInVariable(dest, 3);		// Bit 1 = can input, bit 2 = can output
        }

        // ********************************************************************
        // *****                     Public functions                     *****
        // ********************************************************************

        public void LoadFile(Stream stream)
		{
			_file = stream;

			// test if the stream a blorb file with a ZCOD chunk first
			byte[] header = new byte[12];
            stream.Seek(0, SeekOrigin.Begin);
			if (stream.Length > 12) stream.ReadExactly(header, 0, 12);
			if (Encoding.ASCII.GetString(header[0..4]) == "FORM" && Encoding.ASCII.GetString(header[8..12]) == "IFRS")
			{
                // Found valid header for blorb file, test size and skip to start of z-machine file
                int chunkSize = (header[4] << 24) + (header[5] << 16) + (header[6] << 8) + header[7];
				if (stream.Length >= chunkSize + 8)
				{
                    stream.ReadExactly(header, 0, 12);	// read next 12 bytes
					if (Encoding.ASCII.GetString(header[0..4]) == "RIdx")
					{
						// found resource index
						int idxSize = (header[4] << 24) + (header[5] << 16) + (header[6] << 8) + header[7];
						int resCnt = (header[8] << 24) + (header[9] << 16) + (header[10] << 8) + header[11];
						for (int i = 0; i < resCnt; i++)
						{
							stream.Seek(24 + i * 12, SeekOrigin.Begin);
							stream.ReadExactly(header, 0, 12);              // read one index post
							string role = Encoding.ASCII.GetString(header[0..4]);
							// header[4..8] is the resources id
							int offset = (header[8] << 24) + (header[9] << 16) + (header[10] << 8) + header[11];
                            // read first bytes of resource
                            stream.Seek(offset, SeekOrigin.Begin);
                            stream.ReadExactly(header, 0, 12);
							string type = Encoding.ASCII.GetString(header[0..4]);
							int size = (header[4] << 24) + (header[5] << 16) + (header[6] << 8) + header[7]; 
							int zVersion = header[8];
							if (role == "Exec" && type == "ZCOD" && zVersion > 0 && zVersion < 9)
							{
								// found a z-code chunk
								_memory = new byte[size];
								stream.Seek(offset + 8, SeekOrigin.Begin);
								stream.ReadExactly(_memory, 0, size);
								break;
							}
                        }
                    }
                }
            }
            else if (header[0] > 0 && header[0] < 9)     // else test if file is ordinary z-code file?
            {

                _memory = new byte[stream.Length];
                stream.Seek(0, SeekOrigin.Begin);
                stream.ReadExactly(_memory, 0, (int)stream.Length);
            }

            if (_memory == null)
				throw new Exception("Unknown file format");

            // make copy of original memory for save/restore
			_memoryOriginal = new byte[_memory.Length];
			for (int i = 0; i < _memory.Length; i++) _memoryOriginal[i] = _memory[i];

            _io.SizeChanged += SizeChanged;

			ResetHeader();

			SetupOpcodes();

			if(_version <= 3)
			{
				ParentOffset = ParentOffsetV3;
				SiblingOffset = SiblingOffsetV3;
				ChildOffset = ChildOffsetV3;
				PropertyOffset = PropertyOffsetV3;
				ObjectSize = ObjectSizeV3;
				PropertyDefaultTableSize = PropertyDefaultTableSizeV3;
			}
			else if (_version <= 5 || _version == 7 || _version == 8)
			{
				ParentOffset = ParentOffsetV5;
				SiblingOffset = SiblingOffsetV5;
				ChildOffset = ChildOffsetV5;
				PropertyOffset = PropertyOffsetV5;
				ObjectSize = ObjectSizeV5;
				PropertyDefaultTableSize = PropertyDefaultTableSizeV5;
			}

			ZStackFrame zsf = new ZStackFrame { PC = _pc };
			_stack.Push(zsf);
		}

        public void Run(bool terminateOnInput = false, int returnWhenPC = -1)
        {
            _terminateOnInput = terminateOnInput;

            _running = true;

            while (_running)
            {
                Opcode? opcode;

                Log.Write($"PC: {_stack.Peek().PC:X5}");
                byte o = _memory[_stack.Peek().PC++];
                if (o == 0xbe)
                {
                    o = _memory[_stack.Peek().PC++];
                    opcode = _extOpcodes?[o & 0x1f];
                    // TODO: hack to make this a VAR opcode...
                    o |= 0xc0;
                }
                else if (o < 0x80)
                    opcode = _2Opcodes?[o & 0x1f];
                else if (o < 0xb0)
                    opcode = _1Opcodes?[o & 0x0f];
                else if (o < 0xc0)
                    opcode = _0Opcodes?[o & 0x0f];
                else if (o < 0xe0)
                    opcode = _2Opcodes?[o & 0x1f];
                else
                    opcode = _varOpcodes?[o & 0x1f];
                Log.Write($" Op ({o:X2}): {opcode?.Name} ");
                var args = GetOperands(o);
                opcode?.Handler(args);
                Log.Flush();
                if (_stack.Peek().PC == returnWhenPC) return;
            }
        }

        // ********************************************************************
        // *****                    Private functions                     *****
        // ********************************************************************

        private char Alphabet(int set, int index)
        {
            if (_version > 1 && set == 2 && index == 1) return '\n';        // always newline

            if (_alphabet != 0 && _version > 4) // game uses its own alphabet
            {
                byte c;
                ushort addr = (ushort)(_alphabet + 26 * set + index);
                c = _memory[addr];
                return ZsciiToChar(c);
            }
            else                               // game uses default alphabet
                if (set == 0) return (char)('a' + index);
                else if (set == 1) return (char)('A' + index);
                else if (_version == 1)
                    return " 0123456789.,!?_#'\"/\\<-:()"[index];
                else
                    return " ^0123456789.,!?_#'\"/\\-:()"[index];
        }

        private void Branch(bool flag)
        {
            bool branch;

            byte offset = _memory[_stack.Peek().PC++];
            short newOffset;

            if ((offset & 0x80) == 0x80)
            {
                Log.Write(" [TRUE] ");
                branch = true;
            }
            else
            {
                Log.Write(" [FALSE] ");
                branch = false;
            }

            bool executeBranch = branch && flag || !branch && !flag;

            if ((offset & 0x40) == 0x40)
            {
                offset = (byte)(offset & 0x3f);

                if (offset == 0 && executeBranch)
                {
                    Log.Write(" RFALSE ");
                    OP0_RFalse(null);
                    return;
                }

                if (offset == 1 && executeBranch)
                {
                    Log.Write(" RTRUE ");
                    OP0_RTrue(null);
                    return;
                }

                newOffset = (short)(offset - 2);
            }
            else
            {
                byte offset2 = _memory[_stack.Peek().PC++];
                ushort final = (ushort)((offset & 0x3f) << 8 | offset2);

                // this is a 14-bit number, so set the sign bit properly because we can jump backwards
                if ((final & 0x2000) == 0x2000)
                    final |= 0xc000;

                newOffset = (short)(final - 2);
            }

            if (executeBranch)
                _stack.Peek().PC += (uint)newOffset;

            Log.Write($"-> {_stack.Peek().PC:X5}");
        }

        private ushort CalculateChecksum(byte[] data)
        {
            if (data.Length <= 0x40) return 0;

            int fileLength = GetWord(FileLengthOffset) * 2; // v1-3 * 2
            if (_version > 3) fileLength *= 2;              // v4-5 * 4
            if (_version > 5) fileLength *= 2;              // v6-8 * 8
            fileLength = Math.Min(fileLength, data.Length);

            int checksum = 0;
            for (int i = 0x40; i < fileLength; i++) checksum += data[i];
            return (ushort)checksum;
        }

        private void Call(List<ushort> args, bool storeResult)
        {
            if (args[0] == 0)
            {
                if (storeResult)
                {
                    byte dest = _memory[_stack.Peek().PC++];
                    StoreWordInVariable(dest, 0);
                }
                return;
            }

            uint pc = GetPackedAddress(args[0], true);
            Log.Write($"New PC: {pc:X5}");

            byte storeVar = 0;
            if (storeResult) storeVar = _memory[_stack.Peek().PC++];
            EnterFunction(pc, args, storeResult, storeVar);
        }

        private byte CharToZscii(char c)
        {
            // Takes a Unicode character and returns the corresponding ZSCII code, or 0 if no match is found
            if (c == 0x9b) return 0xfe;  // single click
            if (c == 0x9c) return 0xfd;  // double click
            if (c == 0x9d) return 0xfc;  // menu click
            if (c == 0) return 0;

            byte zchr = UnicodeToZscii(c);
            if (zchr == 0) zchr = UnicodeToZscii('?');

            return zchr;
        }

        private string DecodeZsciiChars(List<byte> chars)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < chars.Count; i++)
            {
                if (chars[i] == 0x00)
                    sb.Append(" ");
                else if (chars[i] >= 0x01 && chars[i] <= 0x03)
                {
                    ushort offset = (ushort)(32 * (chars[i] - 1) + chars[++i]);
                    ushort lookup = (ushort)(_abbreviationsTable + (offset * 2));
                    ushort wordAddr = GetWord(lookup);
                    List<byte> abbrev = GetZsciiChars((ushort)(wordAddr * 2));
                    sb.Append(DecodeZsciiChars(abbrev));
                }
                else if (chars[i] == 0x04)
                    sb.Append(Alphabet(1, chars[++i] - 6));
                else if (chars[i] == 0x05)
                {
                    if (i == chars.Count - 1 || chars[i + 1] == 0x05)
                        break;

                    if (chars[i + 1] == 0x06)
                    {
                        ushort x = (ushort)(chars[i + 2] << 5 | chars[i + 3]);
                        i += 3;
                        sb.Append(ZsciiToChar((byte)x));
                    }
                    else if (chars[i + 1] == 0x07)
                    {
                        sb.AppendLine("");
                        i++;
                    }
                    else
                        sb.Append(Alphabet(2, chars[++i] - 6));
                }
                else
                    sb.Append(Alphabet(0, chars[i] - 6));
            }
            return sb.ToString();
        }

        private ushort[] EncodeText(ushort zscii_text, byte from, byte length)
        {
            byte[] zchars = new byte[12];
            ushort[] codedText = new ushort[3];
            char c;
            int resolution = (_version < 4) ? 2 : 3;
            int idxZChars = 0, idxBuffer = 0;

            // Translate string to a sequence of Z-characters
            while (idxBuffer < (3 * resolution) && idxZChars < 12)
            {
                c = ZsciiToChar(_memory[zscii_text + from + idxBuffer]);
                idxBuffer++;
                if (c != 0 && idxBuffer <= length)
                {
                    int index, set;
                    byte c2;

                    if (c == 32)
                    {
                        zchars[idxZChars] = 0;
                        idxZChars++;
                        continue;
                    }

                    //  Search character in the alphabet
                    bool letterFound = false;
                    for (set = 0; set < 3; set++)
                    {
                        for (index = 0; index < 26; index++)
                            if (c == Alphabet(set, index))
                            {
                                // Character found, store its index 
                                if (set != 0) zchars[idxZChars++] = (byte)(((_version < 3) ? 1 : 3) + set);
                                zchars[idxZChars++] = (byte)(index + 6);
                                letterFound = true;
                                break;
                            }
                        if (letterFound) break;
                    }
                    if (letterFound) continue;

                    // Character not found, store its ZSCII value
                    c2 = CharToZscii(c);

                    zchars[idxZChars++] = 5;
                    zchars[idxZChars++] = 6;
                    zchars[idxZChars++] = (byte)(c2 >> 5);
                    zchars[idxZChars++] = (byte)(c2 & 0x1f);
                }
                else
                    zchars[idxZChars++] = 0x05;
            }

            // Three Z-characters make a 16bit word

            for (idxZChars = 0; idxZChars < resolution; idxZChars++)
                codedText[idxZChars] = (ushort)((zchars[3 * idxZChars + 0] << 10) | (zchars[3 * idxZChars + 1] << 5) | (zchars[3 * idxZChars + 2]));

            codedText[resolution - 1] |= 0x8000;

            return codedText;
        }

        private void EnterFunction(uint address, List<ushort> args, bool storeResult, byte storeVariable)
        {
            ZStackFrame zsf = new ZStackFrame { PC = address, StoreResult = storeResult, StoreVariable = storeVariable };
            _stack.Push(zsf);

            zsf.localCount = _memory[_stack.Peek().PC++];

            if (_version <= 4)
            {
                for (int i = 0; i < zsf.localCount; i++)
                {
                    zsf.Variables[i] = GetWord(_stack.Peek().PC);
                    _stack.Peek().PC += 2;
                }
            }

            for (int i = 0; i < args.Count - 1; i++)
                zsf.Variables[i] = args[i + 1];

            zsf.ArgumentCount = args.Count - 1;

        }

        private void FinishRead(string input)
        {
            if (input != null && _readTextAddr != 0)
            {
                int textMax = _memory[_readTextAddr];
                int wordMax = _memory[_readParseAddr];

                input = input.ToLower().Substring(0, Math.Min(input.Length, textMax));
                Log.Write($"[{input}]");

                int ix = 1;

                if (_version >= 5)
                    _memory[_readTextAddr + ix++] = (byte)input.Length;

                for (int j = 0; j < input.Length; j++, ix++)
                    _memory[_readTextAddr + ix] = CharToZscii(input[j]);   // Store zscii values in textbuffer

                if (_version < 5)
                    _memory[_readTextAddr + ix] = 0;

                if (_readParseAddr != 0) SplitIntoTokens(_readTextAddr, _readParseAddr, 0, false);

                if (_version >= 5)
                {
                    byte dest = _memory[_stack.Peek().PC++];
                    StoreByteInVariable(dest, 13);
                }

                _readTextAddr = 0;
                _readParseAddr = 0;
            }
        }

        private ushort GetObjectAddress(ushort obj)
        {
            ushort objectAddr = (ushort)(_objectTable + PropertyDefaultTableSize + (obj - 1) * ObjectSize);
            return objectAddr;
        }

        private ushort GetObjectNumber(ushort objectAddr)
        {
            if (_version <= 3)
                return _memory[objectAddr];
            return GetWord(objectAddr);
        }

        private string GetObjectName(ushort obj)
        {
            string s = string.Empty;

            if (obj != 0)
            {
                ushort addr = GetPropertyHeaderAddress(obj);
                if (_memory[addr] != 0)
                {
                    List<byte> chars = GetZsciiChars((uint)(addr + 1));
                    s = DecodeZsciiChars(chars);
                }
            }

            return s;
        }

        private ushort GetOperand(OperandType type)
        {
            ushort arg = 0;

            switch (type)
            {
                case OperandType.LargeConstant:
                    arg = GetWord(_stack.Peek().PC);
                    _stack.Peek().PC += 2;
                    Log.Write($"#{arg:X4}, ");
                    break;
                case OperandType.SmallConstant:
                    arg = _memory[_stack.Peek().PC++];
                    Log.Write($"#{arg:X2}, ");
                    break;
                case OperandType.Variable:
                    byte b = _memory[_stack.Peek().PC++];
                    arg = GetVariable(b);
                    break;
            }

            return arg;
        }

        private List<ushort> GetOperands(byte opcode)
        {
            List<ushort> args = new List<ushort>();
            ushort arg;

            // Variable
            if ((opcode & 0xc0) == 0xc0)
            {
                byte types = _memory[_stack.Peek().PC++];
                byte types2 = 0;

                if (opcode == 0xec || opcode == 0xfa)
                    types2 = _memory[_stack.Peek().PC++];

                GetVariableOperands(types, args);
                if (opcode == 0xec || opcode == 0xfa)
                    GetVariableOperands(types2, args);
            }
            // Short
            else if ((opcode & 0x80) == 0x80)
            {
                byte type = (byte)(opcode >> 4 & 0x03);
                arg = GetOperand((OperandType)type);
                args.Add(arg);
            }
            // Long
            else
            {
                arg = GetOperand((opcode & 0x40) == 0x40 ? OperandType.Variable : OperandType.SmallConstant);
                args.Add(arg);

                arg = GetOperand((opcode & 0x20) == 0x20 ? OperandType.Variable : OperandType.SmallConstant);
                args.Add(arg);
            }

            return args;
        }

        private uint GetPackedAddress(ushort address, bool isRoutine)
        {
            switch (_version)
            {
                case 1:
                case 2:
                case 3:
                    return (uint)(address * 2);
                case 4:
                case 5:
                    return (uint)(address * 4);
                case 7:
                    {
                        ushort routine_offset = (ushort)(8 * GetWord(0x28));
                        ushort string_offset = (ushort)(8 * GetWord(0x2A));
                        if (isRoutine)
                            return (uint)(address * 4 + routine_offset);
                        else
                            return (uint)(address * 4 + string_offset);
                    }
                case 8:
                    return (uint)(address * 8);
                default:
                    return 0;
            }
        }

        private ushort GetPropertyAddress(ushort obj, byte prop)
        {
            ushort propHeaderAddr = GetPropertyHeaderAddress(obj);

            // skip past text
            byte size = _memory[propHeaderAddr];
            propHeaderAddr += (ushort)(size * 2 + 1);

            while (_memory[propHeaderAddr] != 0x00)
            {
                byte propInfo = _memory[propHeaderAddr];
                byte propNum = (byte)(propInfo & (_version <= 3 ? 0x1f : 0x3f));

                if (propNum == prop)
                    return propHeaderAddr;

                byte len;

                if (_version > 3 && (propInfo & 0x80) == 0x80)
                {
                    len = (byte)(_memory[++propHeaderAddr] & 0x3f);
                    if (len == 0)
                        len = 64;
                }
                else
                    len = (byte)((propInfo >> (_version <= 3 ? 5 : 6)) + 1);

                propHeaderAddr += (ushort)(len + 1);
            }

            return 0;
        }

        private ushort GetPropertyHeaderAddress(ushort obj)
        {
            ushort objectAddr = GetObjectAddress(obj);
            ushort propAddr = (ushort)(objectAddr + PropertyOffset);
            ushort prop = GetWord(propAddr);
            return prop;
        }

        private uint GetUint(uint address)
        {
            return (uint)(_memory[address] << 24 | _memory[address + 1] << 16 | _memory[address + 2] << 8 | _memory[address + 3]);
        }

        private void GetVariableOperands(byte types, List<ushort> args)
        {
            for (int i = 6; i >= 0; i -= 2)
            {
                byte type = (byte)((types >> i) & 0x03);

                // omitted
                if (type == 0x03)
                    break;

                ushort arg = GetOperand((OperandType)type);
                args.Add(arg);
            }
        }

        private ushort GetVariable(byte variable, bool pop = true)
        {
            ushort val;

            if (variable == 0)
            {
                if (_stack.Peek().RoutineStack.Count == 0)      // HÅS: nothing on stack;
                    val = 0;                                    //      return 0
                else if (pop)
                    val = _stack.Peek().RoutineStack.Pop();
                else
                    val = _stack.Peek().RoutineStack.Peek();
                Log.Write($"SP ({val:X4}), ");
            }
            else if (variable < 0x10)
            {
                val = _stack.Peek().Variables[variable - 1];
                Log.Write($"L{variable - 1:X2} ({val:X4}), ");
            }
            else
            {
                val = GetWord((ushort)(_globals + 2 * (variable - 0x10)));
                Log.Write($"G{variable - 0x10:X2} ({val:X4}), ");
            }
            return val;
        }

        private List<byte> GetZsciiChars(uint address)
        {
            List<byte> chars = new List<byte>();
            ushort word;
            do
            {
                word = GetWord(address);
                chars.AddRange(GetZsciiChar(address));
                address += 2;
            }
            while ((word & 0x8000) != 0x8000);

            return chars;
        }

        private ushort GetWord(uint address)
        {
            return (ushort)(_memory[address] << 8 | _memory[address + 1]);
        }

        private List<byte> GetZsciiChar(uint address)
        {
            List<byte> chars = new List<byte>();

            var word = GetWord(address);

            byte c = (byte)(word >> 10 & 0x1f);
            chars.Add(c);
            c = (byte)(word >> 5 & 0x1f);
            chars.Add(c);
            c = (byte)(word >> 0 & 0x1f);
            chars.Add(c);

            return chars;
        }

        private ushort LookupWordInDictionary(ushort buffer, ushort from, ushort length, ushort dictionary)
        {
            ushort entryAddr;
            int entryNumber;
            bool sorted = true;		// asume that entries are sorted
            int resolution = (_version < 4) ? 2 : 3;
            byte countSeparators = _memory[dictionary];
            byte entryLength = _memory[dictionary + countSeparators + 1];
            ushort entryCount = GetWord((ushort)(dictionary + countSeparators + 2));

            ushort[] codedText = EncodeText(buffer, (byte)from, (byte)length);

            dictionary += (ushort)(countSeparators + 4);

            if ((entryCount & 0x8000) == 0x8000)     // bad luck, entries aren't sorted
            {
                entryCount = (byte)(0x10000 - entryCount);
                sorted = false;
            }

            int lower = 0;
            int upper = entryCount - 1;

            while (lower <= upper)
            {
                if (sorted)  // binary search
                    entryNumber = (lower + upper) / 2;
                else         // linear search
                    entryNumber = lower;

                entryAddr = (ushort)(dictionary + entryNumber * entryLength);

                // compare word to dictionary entry
                bool match = true;
                bool searchAfter = false;
                for (int i = 0; i < resolution; i++)
                {
                    ushort entry = GetWord((ushort)(entryAddr + i * 2));
                    if (codedText[i] != entry)
                    {
                        match = false;
                        if (codedText[i] > entry) searchAfter = true;
                        break;
                    }
                }

                if (match) return entryAddr;   // exact match found, return now

                if (sorted)  // binary search
                    if (searchAfter)
                        lower = entryNumber + 1;
                    else
                        upper = entryNumber - 1;
                else         // linear search
                    lower++;
            }

            // no exact match has been found
            return 0;
        }

        private ushort PrintObjectInfo(ushort obj, bool properties)
        {
            if (obj == 0)
                return 0;

            ushort startAddr = GetObjectAddress(obj);

            ulong attributes = (ulong)GetUint(startAddr) << 16 | GetWord((uint)(startAddr + 4));
            ushort parent = GetObjectNumber((ushort)(startAddr + ParentOffset));
            ushort sibling = GetObjectNumber((ushort)(startAddr + SiblingOffset));
            ushort child = GetObjectNumber((ushort)(startAddr + ChildOffset));
            ushort propAddr = GetWord((uint)(startAddr + PropertyOffset));

            Log.Write($"{obj} ({obj:X2}) at {propAddr:X5}: ");

            byte size = _memory[propAddr++];
            string s = string.Empty;
            if (size > 0)
            {
                var name = GetZsciiChars(propAddr);
                s = DecodeZsciiChars(name);
            }

            propAddr += (ushort)(size * 2);

            Log.WriteLine($"[{s}] A:{attributes:X12} P:{parent}({parent:X2}) S:{sibling}({sibling:X2}) C:{child}({child:X2})");

            if (properties)
            {
                string ss = string.Empty;
                for (int i = 47; i >= 0; i--)
                {
                    if (((attributes >> i) & 0x01) == 0x01)
                    {
                        ss += 47 - i + ", ";
                    }
                }

                Log.WriteLine("Attributes: " + ss);

                while (_memory[propAddr] != 0x00)
                {
                    byte propInfo = _memory[propAddr];
                    byte len;
                    if (_version > 3 && (propInfo & 0x80) == 0x80)
                        len = (byte)(_memory[propAddr + 1] & 0x3f);
                    else
                        len = (byte)((propInfo >> (_version <= 3 ? 5 : 6)) + 1);
                    byte propNum = (byte)(propInfo & (_version <= 3 ? 0x1f : 0x3f));

                    Log.Write($"  P:{propNum:X2} at {propAddr:X4}: ");
                    for (int i = 0; i < len; i++)
                        Log.Write($"{_memory[propAddr++]:X2} ");
                    Log.WriteLine("");
                    propAddr++;
                }
            }

            return propAddr;
        }

        private void PrintString(string s)
        {
            if (_outputMemory)
            {
                ushort address = _outputMemoryStack.Peek();
                ushort length = GetWord(address);
                s = s.Replace("\r\n", "\r");      // Non UNIX
                s = s.Replace("\n", "\r");        // UNIX
                for (int i = 0; i < s.Length; i++)
                    _memory[address + length + 2 + i] = CharToZscii(s[i]);   // Store zscii value in table buffer
                StoreWord(address, (ushort)(length + s.Length));
            }
            else
            {
                if (_outputScreen) _io.Print(s);
                // TODO transcribing
            }
        }

        private void PrintTree(ushort obj, int depth)
        {
            while (obj != 0)
            {
                for (int i = 0; i < depth; i++)
                    Log.Write(" . ");

                PrintObjectInfo(obj, false);
                ushort addr = GetObjectAddress(obj);
                ushort child = GetObjectNumber((ushort)(addr + ChildOffset));
                obj = GetObjectNumber((ushort)(addr + SiblingOffset));
                if (child != 0)
                    PrintTree(child, depth + 1);
            }
        }

        private void ResetHeader()
		{
            _outputScreen = true;
            _stack.Clear();

            _version = _memory[Version];
            _pc = GetWord(InitialPC);
            _dictionary = GetWord(DictionaryOffset);
            _objectTable = GetWord(ObjectTableOffset);
            _globals = GetWord(GlobalVarOffset);
            _abbreviationsTable = GetWord(AbbreviationTableOffset);
            _alphabet = GetWord(AlphabetOffset);
            _dynamicMemory = GetWord(StaticMemoryOffset);

            _unicodeTable = 0;
            if (GetWord(HeaderExtOffset) != 0)
                if (GetWord(GetWord(HeaderExtOffset)) > 2) _unicodeTable = GetWord((uint)(GetWord(HeaderExtOffset) + 6));

            // flags1
            if (_version <= 3)
            {
				if (_io.StatusLineAvailable) _memory[0x01] |= 0x10; else _memory[0x01] &= 0xEF;
                if (_io.ScreenSplitAvailable) _memory[0x01] |= 0x20; else _memory[0x01] &= 0xDF;
                if (_io.VariablePitchAvailable) _memory[0x01] |= 0x40; else _memory[0x01] &= 0xBF;
            }
            else
            {
                if (_io.ColoursAvailable) _memory[0x01] = 0x01; else _memory[0x01] = 0x00;
                if (_io.PictureDisplayAvailable) _memory[0x01] |= 0x02;
                if (_io.BoldfaceAvailable) _memory[0x01] |= 0x04;
                if (_io.ItalicAvailable) _memory[0x01] |= 0x08;
                if (_io.FixedSpaceAvailable) _memory[0x01] |= 0x10;
                if (_io.SoundAvailable) _memory[0x01] |= 0x20; 
                if (_io.TimedInputAvailable) _memory[0x01] |= 0x80; 
            }

            //ushort flags2 = 16; // always support UNDO

            //if (io.Transcripting)
            //    flags2 |= 1;
            //if (io.ForceFixedPitch)
            //    flags2 |= 2;
            //if (io.GraphicsFontAvailable)
            //    flags2 |= 8;

            //// TODO: support mouse input (flags2 & 32)

            //SetByte(0x1, flags1);
            //SetWord(0x10, (short)flags2);

            //io.Transcripting = (flags2 & 1) != 0;
            //io.ForceFixedPitch = (flags2 & 2) != 0;

            _memory[0x1E] = 2;                      // interpreter platform, Apple 2 for BZ (TODO make IO set this)
            _memory[0x1F] = (byte)'A';              // interpreter version
            _memory[0x20] = _io.HeightChars;        // screen height (rows)
            _memory[0x21] = _io.WidthChars;         // screen width (columns)
            StoreWord(0x22, _io.WidthUnits);        // screen width (units)
            StoreWord(0x24, _io.HeightUnits);       // screen height (units)
            _memory[0x26] = _io.FontWidth;          // font width (units)
            _memory[0x27] = _io.FontHeight;         // font height (units)
            _memory[0x2C] = _io.DefaultBackground;  // default background color
            _memory[0x2D] = _io.DefaultForeground;  // default background color
            StoreWord(0x32, 0x0101);                // z-machine standard version
        }

        private void SetObjectNumber(ushort objectAddr, ushort obj)
        {
            if (_version <= 3)
                _memory[objectAddr] = (byte)obj;
            else
                StoreWord(objectAddr, obj);
        }

        private void SizeChanged(object sender, EventArgs e)
        {
            _memory[0x20] = _io.HeightChars;  // screen height (rows)
            _memory[0x21] = _io.WidthChars;   // screen width (columns)
            StoreWord(0x22, _io.WidthUnits);  // screen width (units)
            StoreWord(0x24, _io.HeightUnits); // screen height (units)
            _memory[0x26] = _io.FontWidth;    // font width (units)
            _memory[0x27] = _io.FontHeight;   // font height (units)
        }

        private void SplitIntoTokens(ushort buffer, ushort parse, ushort dictionary, bool flag)
        {
            ushort addr1 = buffer, addr2 = 0;
            byte c = 0, length = 0;

            if (dictionary == 0) dictionary = _dictionary;

            // Reset parse buffer (set number of tokens to 0 (v5+)
            _memory[parse + 1] = 0;

            if (_version > 4) length = _memory[++addr1];

            // Move over text buffer and tokenise each word into parse buffer
            do
            {
                ushort addrSeparator;
                byte countSeparator, separator;

                // get next character
                addr1++;
                if (_version > 4 && addr1 == buffer + 2 + length)
                    c = 0;
                else
                    c = _memory[addr1];

                // Check if separator
                addrSeparator = dictionary;
                countSeparator = _memory[addrSeparator];
                addrSeparator++;
                if (countSeparator > 0)
                {
                    do
                    {
                        separator = _memory[addrSeparator];
                        addrSeparator++;
                    } while (c != separator && --countSeparator != 0);
                }

                // This could be the start or the end of a word
                if (countSeparator == 0 && c != 0x20 && c != 0)
                {
                    if (addr2 == 0) addr2 = addr1;
                }
                else if (addr2 != 0)
                {
                    StoreToken(buffer, (ushort)(addr1 - addr2), (ushort)(addr2 - buffer), parse, dictionary, flag);
                    addr2 = 0;
                }

                // Translate separator (which is a word in its own right)
                if (countSeparator != 0)
                    StoreToken(buffer, 1, (ushort)(addr1 - buffer), parse, dictionary, flag);
            } while (c != 0);
        }


        private void StoreByteInVariable(byte dest, byte value)
        {
            if (dest == 0)
            {
                Log.Write($"-> SP ({value:X4}), ");
                _stack.Peek().RoutineStack.Push(value);
            }
            else if (dest < 0x10)
            {
                Log.Write($"-> L{dest - 1:X2} ({value:X4}), ");
                _stack.Peek().Variables[dest - 1] = value;
            }
            else
            {
                // this still gets written as a word...write the byte to addr+1
                Log.Write($"-> G{dest - 0x10:X2} ({value:X4}), ");
                _memory[_globals + 2 * (dest - 0x10)] = 0;
                _memory[_globals + 2 * (dest - 0x10) + 1] = value;
            }
        }

        private void StoreToken(ushort buffer, ushort length, ushort from, ushort parse, ushort dictionary, bool flag)
        {
            ushort addr;
            byte maxTokens = _memory[parse];
            byte countTokens = _memory[parse + 1];

            // sufficient space left for token?
            if (countTokens < maxTokens)
            {
                _memory[parse + 1] = (byte)(countTokens + 1);
                addr = LookupWordInDictionary(buffer, from, length, dictionary);

                if (addr != 0 || !flag)
                {
                    //parse += (ushort)(countTokens * 4 + 2);
                    StoreWord((ushort)(parse + countTokens * 4 + 2), addr);
                    _memory[parse + countTokens * 4 + 4] = (byte)length;
                    _memory[parse + countTokens * 4 + 5] = (byte)from;
                }
            }
        }

        private void StoreWordInVariable(byte dest, ushort value, bool push = true)
        {
            if (dest == 0)
            {
                Log.Write($"-> SP ({value:X4}), ");
                if (!push)
                    _stack.Peek().RoutineStack.Pop();
                _stack.Peek().RoutineStack.Push(value);
            }
            else if (dest < 0x10)
            {
                Log.Write($"-> L{dest - 1:X2} ({value:X4}), ");
                _stack.Peek().Variables[dest - 1] = value;
            }
            else
            {
                Log.Write($"-> G{dest - 0x10:X2} ({value:X4}), ");
                StoreWord((ushort)(_globals + 2 * (dest - 0x10)), value);
            }
        }

        private void StoreUint(uint address, uint val)
        {
            _memory[address + 0] = (byte)(val >> 24);
            _memory[address + 1] = (byte)(val >> 16);
            _memory[address + 2] = (byte)(val >> 8);
            _memory[address + 3] = (byte)(val >> 0);
        }

        private void StoreWord(ushort address, ushort value)
        {
            _memory[address + 0] = (byte)(value >> 8);
            _memory[address + 1] = (byte)value;
        }

        private byte[] ToBigEndian(UInt32 number)
        {
            byte[] bytes = BitConverter.GetBytes(number);
            if (BitConverter.IsLittleEndian) Array.Reverse(bytes);
            return bytes;
        }

        private byte UnicodeToZscii(char c)
        {
            if (c >= 0xa0)                // latin1 min
            {

                if (_unicodeTable != 0)   // game has its own Unicode table
                {
                    byte N = _memory[_unicodeTable];

                    for (int i = 0x9b; i < 0x9b + N; i++)
                    {
                        ushort addr = (ushort)(_unicodeTable + 1 + 2 * (i - 0x9b));
                        ushort unicode = GetWord(addr);

                        if (c == unicode) return (byte)i;
                    }
                    return 0;
                }
                else                      // game uses standard set       
                {
                    for (int i = 0x9b; i <= 0xdf; i++)
                        if (c == _latin1Extra[i - 0x9b])
                            return (byte)i;

                    return 0;
                }
            }

            return (byte)c;
        }

        private char ZsciiToChar(byte c)
        {
            // Takes a ZSCII character and translates it to Unicode.
            if (c == 0xfe) return (char)0x9b;  // single click
            if (c == 0xfd) return (char)0x9c;  // double click
            if (c == 0xfc) return (char)0x9d;  // menu click

            if (c >= 0x9b) //TODO && story_id != BEYOND_ZORK)
            {
                if (_unicodeTable != 0)   // game has its own Unicode table
                {
                    byte N = _memory[_unicodeTable];

                    if (c - 0x9b < N)
                    {
                        ushort addr = (ushort)(_unicodeTable + 1 + 2 * (c - 0x9b));
                        ushort unicode = GetWord(addr);

                        if (unicode < 0x20) return '?';

                        return (char)unicode;
                    }
                    else
                        return '?';
                }
                else                      // game uses standard set
                    if (c <= 0xdf) return _latin1Extra[c - 0x9b];
                    else return '?';
            }

            return (char)c;
        }

        // ********************************************************************
        // *****                  Private functions, IO                   *****
        // ********************************************************************

        private void QuetzalRestore(Stream stream)
        {
            BinaryReader br = new BinaryReader(stream);
            stream.Position = 0;

            // ************************
            // *** Read FORM chunk ***
            // ************************
            UInt32 formSize = 0;
            if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "FORM")
            {
                PrintString("This is not a saved game file!\n");
                stream.Close();
                return;
            }
            else
                formSize = BitConverter.ToUInt32(br.ReadBytes(4).Reverse().ToArray(), 0);

            // ************************
            // *** Read IFZS chunk ***
            // ************************
            if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "IFZS")
            {
                PrintString("This is not a saved game file!\n");
                stream.Close();
                return;
            }

            // *******************************************
            // *** Read IFhd, CMem, UMem & Stks chunks ***
            // *******************************************
            uint pc = 0;
            while (stream.Position < stream.Length)
            {
                string chunkId = Encoding.ASCII.GetString(br.ReadBytes(4));
                uint chunkSize = BitConverter.ToUInt32(br.ReadBytes(4).Reverse().ToArray(), 0);
                switch (chunkId)
                {
                    case "IFhd":
                        ushort release = (ushort)(br.ReadByte() * 256 + br.ReadByte());
                        byte[] serial = br.ReadBytes(6);
                        ushort checksum = (ushort)(br.ReadByte() * 256 + br.ReadByte());
                        if (release != GetWord(0x0002) || !serial.SequenceEqual(_memory[0x0012..0x0018]) || checksum != GetWord(0x001c))
                        {
                            PrintString("File was not saved from this story!\n");
                            stream.Close();
                            return;
                        }
                        pc = (uint)(br.ReadByte() * 0x10000 + br.ReadByte() * 0x100 + br.ReadByte());
                        br.ReadByte(); // padding byte
                        break;
                    case "CMem":
                        // Compressed memory chunk, XORed with original memory. Quetzal spec 3.2
                        byte[] compressedMemory = br.ReadBytes((int)chunkSize);
                        byte[] memoryXORed = new byte[_dynamicMemory];
                        int offset = 0, k = 0;
                        while (k < chunkSize)
                        {
                            if (compressedMemory[k] != 0)
                            {
                                memoryXORed[offset++] = compressedMemory[k++]; // non-zero, copy
                            }
                            else
                            {
                                k++;
                                int count = compressedMemory[k++] + 1;
                                for (int i = 0; i < count; i++) memoryXORed[offset++] = 0; // zero byte, write count of zeros
                            }
                        }
                        for (int i = 0; i < _dynamicMemory; i++)
                            _memory[i] = (byte)(_memoryOriginal[i] ^ memoryXORed[i]); // XOR to restore memory to saved state
                        break;
                    case "UMem":
                        // Uncompressed memory chunk
                        byte[] savedMemory = br.ReadBytes((int)chunkSize);
                        for (int i = 0; i < chunkSize; i++)
                            _memory[i] = savedMemory[i];
                        break;
                    case "Stks":
                        int pos = 0;
                        uint returnPC = 0;
                        _stack.Clear();
                        while (pos < chunkSize)
                        {
                            // read data in stack frame header
                            returnPC = (uint)(br.ReadByte() * 0x10000 + br.ReadByte() * 0x100 + br.ReadByte());
                            byte flags = br.ReadByte();
                            byte storeVar = br.ReadByte();
                            byte argMask = br.ReadByte();
                            ushort stackSize = (ushort)(br.ReadByte() * 256 + br.ReadByte());
                            pos += 8;

                            ZStackFrame zsf = new ZStackFrame();
                            if (_stack.Count > 0) _stack.Peek().PC = returnPC;  // returnPC is the PC of the caller (stack frame "above")
                            zsf.StoreResult = (flags & 0x10) == 0;
                            zsf.localCount = (byte)(flags & 0x0f);
                            zsf.StoreVariable = storeVar;

                            for (int i = 0; i < 7; i++) if ((argMask & (1 << i)) > 0) zsf.ArgumentCount++;

                            // read and set local variables
                            for (int i = 0; i < zsf.localCount; i++)
                            {
                                zsf.Variables[i] = (ushort)(br.ReadByte() * 256 + br.ReadByte());
                                pos += 2;
                            }

                            // read and set routine stack
                            for (int i = 0; i < stackSize; i++)
                            {
                                zsf.RoutineStack.Push((ushort)(br.ReadByte() * 256 + br.ReadByte()));
                                pos += 2;
                            }
                            _stack.Push(zsf);	// push frame on stack
                        }
                        _stack.Peek().PC = pc; // PC on top of stack is pc-value from IFhd chunk
                        break;
                    default:
                        // skip unknown chunk
                        stream.Position += chunkSize;
                        break;
                }
            }
        }

        private Stream QuetzalSave()
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter bw = new BinaryWriter(ms);

            // *************************
            // *** Write FORM header ***
            // *************************
            bw.Write(Encoding.ASCII.GetBytes("FORM"));
            bw.Write((UInt32)0);				// Write placeholder for totalsize, will be updated later

            // *****************************
            // *** Write IFZS identifier ***
            // *****************************
            bw.Write(Encoding.ASCII.GetBytes("IFZS"));

            // ************************
            // *** Write IFhd chunk ***
            // ************************
            bw.Write(Encoding.ASCII.GetBytes("IFhd"));
            bw.Write(ToBigEndian(13)[0..4]);    // chunk size
            bw.Write(_memory[0x0002..0x0004]);  // release number, word at 0x0002 in z-machine header
            bw.Write(_memory[0x0012..0x0018]);  // serial number, 6 bytes at 0x0012 in z-machine header
            bw.Write(_memory[0x001c..0x001e]);  // checksum, word at 0x001c in z-machine header
            uint pc = _stack.Peek().PC;
            bw.Write(ToBigEndian(pc)[1..4]);    // write pc (24-bit value)
            bw.Write((byte)0);                  // padding

            // ************************
            // *** Write CMem chunk ***
            // ************************
            bw.Write(Encoding.ASCII.GetBytes("CMem"));

            // XOR orginal dynamic memory with current memory
            byte[] memoryXORed = new byte[_dynamicMemory];
            for (int i = 0; i < _dynamicMemory; i++) memoryXORed[i] = (byte)(_memoryOriginal[i] ^ _memory[i]);

            // Compress the XORed memory. run-length encoding for zero bytes (Quetzal spec 3.2).
            byte[] memoryCompressed = new byte[_dynamicMemory * 2];
            int offset = 0, k = 0, lastOffsetWithData = 0;
            byte count;
            while (k < _dynamicMemory)
            {
                if (memoryXORed[k] != 0)
                {
                    memoryCompressed[offset++] = memoryXORed[k++]; // non-zero, copy
                    lastOffsetWithData = offset;
                }
                else
                {
                    count = 0;
                    k++;
                    while (k < _dynamicMemory && memoryXORed[k] == 0 && count < 255)
                    {
                        count++;
                        k++;
                    }
                    // Write zero byte and run length
                    memoryCompressed[offset++] = 0;
                    memoryCompressed[offset++] = count;
                }
            }
            bw.Write(ToBigEndian((UInt32)lastOffsetWithData)[0..4]);    // chunk size
            bw.Write(memoryCompressed, 0, lastOffsetWithData);          // write compressed memory

            // ************************
            // *** Write Stks chunk ***
            // ************************
            long startOfStks = ms.Position;
            bw.Write(Encoding.ASCII.GetBytes("Stks"));
            bw.Write((UInt32)0);        // Write placeholder for chunksize, will be updated later

            // write stack frames (oldest first)
            ZStackFrame[] sa = _stack.ToArray();
            Array.Reverse(sa);
            UInt32 returnPC = 0;
            for (int i = 0; i < sa.Length; i++)
            {
                ZStackFrame zsf = sa[i];
                byte flags = 0, argMask = 0;
                bw.Write(ToBigEndian(returnPC)[1..4]);                                      // Write return PC (24-bit)

                if (!zsf.StoreResult) flags |= 0x10;                                        // p = 1, discard result
                flags |= Math.Min(zsf.localCount, (byte)0x0f);                              // v = local count in low bits
                bw.Write(flags);                                                            // Write flags

                byte storeVar = 0;
                if (zsf.StoreResult) storeVar = (byte)zsf.StoreVariable;
                bw.Write(storeVar);                                                         // Write store variable

                for (int j = 0; j < zsf.ArgumentCount; j++) argMask |= (byte)(1 << j);      // Build argument mask
                bw.Write((byte)(argMask & 0x7f));                                           // Write argument mask

                ushort[] rtnStack = zsf.RoutineStack.ToArray();
                Array.Reverse(rtnStack);
                bw.Write(ToBigEndian((UInt32)rtnStack.Length)[2..4]);                       // Write stack size (16-bit)

                for (int j = 0; j < zsf.localCount; j++)
                    bw.Write(ToBigEndian(zsf.Variables[j])[2..4]);                          // Write local variables

                for (int j = 0; j < rtnStack.Length; j++)
                    bw.Write(ToBigEndian(rtnStack[j])[2..4]);                               // Write routine stack

                returnPC = zsf.PC;
            }
            ms.Position = startOfStks + 4;
            bw.Write(ToBigEndian((UInt32)(ms.Length - startOfStks - 8))[0..4]);             // Update Stks chunk size

            ms.Position = 4;
            bw.Write(ToBigEndian((UInt32)ms.Length - 8)[0..4]);                             // Update FORM chunk size

            ms.Position = 0;
            return ms;
        }

        private void RestoreState(Stream stream)
        {
            // This is a simple restore state function, currently used for UNDO (but the stream could also be used for permanent saved games)
            BinaryReader br = new BinaryReader(stream);
            stream.Position = 0;
            _readParseAddr = br.ReadUInt16();
            _readTextAddr = br.ReadUInt16();
            stream.ReadExactly(_memory, 0, _dynamicMemory - 1);
            DataContractJsonSerializer dcs = new DataContractJsonSerializer(typeof(Stack<ZStackFrame>));
            _stack = (Stack<ZStackFrame>)dcs.ReadObject(stream);
            stream.Dispose();
        }

        private Stream SaveState()
		{
            // This is a simple save state function, currently used for UNDO (but the stream could also be used for permanent saved games)
            MemoryStream ms = new MemoryStream();
			BinaryWriter bw = new BinaryWriter(ms);
			bw.Write(_readParseAddr);
			bw.Write(_readTextAddr);
			bw.Write(_memory, 0, _dynamicMemory - 1);
			DataContractJsonSerializer dcs = new DataContractJsonSerializer(typeof(Stack<ZStackFrame>));
			dcs.WriteObject(ms, _stack);
			ms.Position = 0;
			return ms;
		}

    }
}
