// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Debug;

namespace Unicomp.Core.Tests.Debug;

/// <summary>
/// Pruebas de libro del lector de GDB/MI (MiParser, MiValue, MiText): la gramática del capítulo
/// «GDB/MI» del manual (Output Syntax, Stream Records, Async Records, Breakpoint Information,
/// Frame Information y los ejemplos de -break-insert, -stack-list-frames, -stack-list-variables,
/// -var-create, -var-list-children, -data-read-memory-bytes, -thread-info y *stopped) y las
/// líneas reales que soltó xtensa-esp-elf-gdb contra el ESP32 emulado.
/// </summary>
public sealed class MiParserTests
{
    // Líneas reales de xtensa-esp-elf-gdb, copiadas tal cual.
    private const string StoppedReal = """
        *stopped,reason="breakpoint-hit",disp="keep",bkptno="1",frame={addr="0x400812d8",func="isrViento",args=[],file="D:\\cosas uni\\Sensores\\estacion_meteorologica\\firmware\\estacion_meteo/estacion_meteo.ino",fullname="D:\\cosas uni\\Sensores\\estacion_meteorologica\\firmware\\estacion_meteo\\estacion_meteo.ino",line="88",arch="xtensa"},thread-id="2",stopped-threads="all"
        """;

    private const string ThreadInfoReal = """
        ^done,threads=[{id="1",target-id="Thread 1.1",details="CPU#0 [running]",frame={level="0",addr="0x4000fcae",func="??",args=[],arch="xtensa"},state="stopped"},{id="2",target-id="Thread 1.2",details="CPU#1 [halted ]",frame={level="0",addr="0x40000400",func="??",args=[],arch="xtensa"},state="stopped"}],current-thread-id="1"
        """;

    private const string ValueReal = """
        ^done,value="\"loopTask\\000\\000\\000\\000\\000\\000\\000\\000\""
        """;

    // ---- cabeceras: ficha, clases de resultado, error ----

    /// <summary>Ucrev3, hallazgo 3: un punto con varias ubicaciones trae las demás como tuplas sin nombre tras <c>bkpt={…}</c> (manual de GDB/MI).</summary>
    [Fact]
    public void Las_ubicaciones_de_un_punto_con_varias_son_tuplas_sin_nombre_tras_la_primera()
    {
        var r = MiParser.Parse("^done,bkpt={number=\"1\",addr=\"<MULTIPLE>\",times=\"0\"},{number=\"1.1\",fullname=\"/a/c.cpp\",line=\"3\"},{number=\"1.2\",fullname=\"/b/c.cpp\",line=\"3\"}");
        Assert.Equal("<MULTIPLE>", r.Results["bkpt"]!.Str("addr"));
        var places = r.Results.Items.Where(i => i.Name is null).Select(i => i.Value).ToList();
        Assert.Equal(["/a/c.cpp", "/b/c.cpp"], places.Select(p => p.Str("fullname")));
    }

    [Fact]
    public void El_prompt_gdb_se_ley()
    {
        var r = MiParser.Parse("(gdb)");
        Assert.Equal(MiRecordKind.Prompt, r.Kind);
        Assert.Null(r.Token);
        Assert.Equal("", r.Class);
        Assert.Empty(r.Results.Items);
        Assert.Null(r.Stream);
        Assert.Equal(MiRecordKind.Prompt, MiParser.Parse("(gdb) \r\n").Kind);
    }

    [Fact]
    public void La_ficha_va_delante_de_la_clase()
    {
        var r = MiParser.Parse("12^done");
        Assert.Equal((long?)12, r.Token);
        Assert.Equal(MiRecordKind.Result, r.Kind);
        Assert.Equal("done", r.Class);
        Assert.False(r.IsError);
    }

    [Theory]
    [InlineData("^done", "done")]
    [InlineData("^running", "running")]
    [InlineData("^connected", "connected")]
    [InlineData("^exit", "exit")]
    public void Las_clases_de_resultado_sin_campos(string line, string cls)
    {
        var r = MiParser.Parse(line);
        Assert.Equal(MiRecordKind.Result, r.Kind);
        Assert.Equal(cls, r.Class);
        Assert.Empty(r.Results.Items);
        Assert.Null(r.Stream);
    }

    [Fact]
    public void El_error_trae_msg_y_code()
    {
        var r = MiParser.Parse("""
            ^error,msg="Undefined command.",code="undefined-command"
            """);
        Assert.Equal(MiRecordKind.Result, r.Kind);
        Assert.True(r.IsError);
        Assert.Equal("Undefined command.", r.ErrorMessage);
        Assert.Equal("undefined-command", r.Results.Str("code"));
    }

    [Fact]
    public void El_error_sin_msg_no_tiene_mensaje()
    {
        var r = MiParser.Parse("^error");
        Assert.True(r.IsError);
        Assert.Null(r.ErrorMessage);
    }

    // ---- líneas reales del ESP32 emulado ----

    [Fact]
    public void Un_stopped_trae_el_marco_con_archivo_y_linea()
    {
        var r = MiParser.Parse(StoppedReal);
        Assert.Equal(MiRecordKind.ExecAsync, r.Kind);
        Assert.Equal("stopped", r.Class);
        Assert.Equal("breakpoint-hit", r.Results.Str("reason"));
        Assert.Equal("keep", r.Results.Str("disp"));
        Assert.Equal((int?)1, r.Results.Number("bkptno"));
        Assert.Equal((int?)2, r.Results.Number("thread-id"));
        Assert.Equal("all", r.Results.Str("stopped-threads"));

        var frame = r.Results["frame"]!;
        Assert.Equal((ulong?)0x400812d8, frame.Address("addr"));
        Assert.Equal("isrViento", frame.Str("func"));
        Assert.Equal((int?)88, frame.Number("line"));
        Assert.Equal("xtensa", frame.Str("arch"));
        Assert.Equal("""D:\cosas uni\Sensores\estacion_meteorologica\firmware\estacion_meteo/estacion_meteo.ino""", frame.Str("file"));
        Assert.Equal("""D:\cosas uni\Sensores\estacion_meteorologica\firmware\estacion_meteo\estacion_meteo.ino""", frame.Str("fullname"));

        var args = frame["args"]!;
        Assert.True(args.IsList);
        Assert.Empty(args.Items);
    }

    [Fact]
    public void Un_thread_info_lista_las_dos_cpus()
    {
        var r = MiParser.Parse(ThreadInfoReal);
        Assert.Equal(MiRecordKind.Result, r.Kind);
        Assert.Equal("done", r.Class);
        Assert.Equal("1", r.Results.Str("current-thread-id"));

        var threads = r.Results["threads"]!.All().ToList();
        Assert.Equal(2, threads.Count);
        Assert.Equal((int?)1, threads[0].Number("id"));
        Assert.Equal("Thread 1.1", threads[0].Str("target-id"));
        Assert.Equal("CPU#0 [running]", threads[0].Str("details"));
        Assert.Equal("stopped", threads[0].Str("state"));
        Assert.Equal("CPU#1 [halted ]", threads[1].Str("details"));
        Assert.Equal((int?)2, threads[1].Number("id"));

        var frame = threads[0]["frame"]!;
        Assert.Equal((ulong?)0x4000fcae, frame.Address("addr"));
        Assert.Equal("??", frame.Str("func"));
        Assert.True(frame["args"]!.IsList);
        Assert.Empty(frame["args"]!.Items);
    }

    [Fact]
    public void Un_value_con_octales_escapados_dos_veces()
    {
        var r = MiParser.Parse(ValueReal);
        Assert.Equal("\"loopTask\\000\\000\\000\\000\\000\\000\\000\\000\"", r.Results.Str("value"));
    }

    [Fact]
    public void Un_bloque_de_memoria_trae_contenido_hex()
    {
        var r = MiParser.Parse("""^done,memory=[{begin="0x3ff44004",offset="0x00000000",end="0x3ff4400c",contents="0000600000000000"}]""");
        var block = Assert.Single(r.Results["memory"]!.All());
        Assert.Equal((ulong?)0x3ff44004, block.Address("begin"));
        Assert.Equal((ulong?)0, block.Address("offset"));
        Assert.Equal((ulong?)0x3ff4400c, block.Address("end"));
        Assert.Equal("0000600000000000", block.Str("contents"));
    }

    [Fact]
    public void Thread_group_added_es_un_aviso()
    {
        var r = MiParser.Parse("""
            =thread-group-added,id="i1"
            """);
        Assert.Equal(MiRecordKind.NotifyAsync, r.Kind);
        Assert.Equal("thread-group-added", r.Class);
        Assert.Equal("i1", r.Results.Str("id"));
    }

    [Fact]
    public void El_log_de_gdb_avisa_de_debug_aranges()
    {
        var r = MiParser.Parse("""
            &"warning: Section .debug_aranges in D:\\Programas\\x.elf entry at offset 312 does not exists, ignoring .debug_aranges.\n"
            """);
        Assert.Equal(MiRecordKind.Log, r.Kind);
        Assert.Equal("warning: Section .debug_aranges in D:\\Programas\\x.elf entry at offset 312 does not exists, ignoring .debug_aranges.\n", r.Stream);
        Assert.Equal("", r.Class);
        Assert.Empty(r.Results.Items);
    }

    [Fact]
    public void La_consola_muestra_la_linea_fuente()
    {
        var r = MiParser.Parse("""
            ~"88\tvoid IRAM_ATTR isrViento() {\n"
            """);
        Assert.Equal(MiRecordKind.Console, r.Kind);
        Assert.Equal("88\tvoid IRAM_ATTR isrViento() {\n", r.Stream);
    }

    [Fact]
    public void El_error_real_del_paquete_g()
    {
        var r = MiParser.Parse("""
            ^error,msg="Remote 'g' packet reply is too long (expected 388 bytes, got 628 bytes): acfc"
            """);
        Assert.True(r.IsError);
        Assert.Equal("Remote 'g' packet reply is too long (expected 388 bytes, got 628 bytes): acfc", r.ErrorMessage);
    }

    // ---- ejemplos del manual ----

    [Fact]
    public void El_break_insert_del_manual()
    {
        var r = MiParser.Parse("""
            ^done,bkpt={number="1",type="breakpoint",disp="keep",enabled="y",addr="0x0001000c",func="main",file="hello.c",fullname="/home/foo/hello.c",line="64",thread-groups=["i1"],times="0"}
            """);
        var bkpt = r.Results["bkpt"]!;
        Assert.False(bkpt.IsList);
        Assert.Equal((int?)1, bkpt.Number("number"));
        Assert.Equal("breakpoint", bkpt.Str("type"));
        Assert.Equal("y", bkpt.Str("enabled"));
        Assert.Equal((ulong?)0x1000c, bkpt.Address("addr"));
        Assert.Equal("main", bkpt.Str("func"));
        Assert.Equal((int?)64, bkpt.Number("line"));
        Assert.Equal("i1", Assert.Single(bkpt["thread-groups"]!.All()).Text);
    }

    [Fact]
    public void El_stack_list_frames_del_manual()
    {
        var r = MiParser.Parse("""
            ^done,stack=[frame={level="0",addr="0x0001076c",func="foo",file="recursive2.c",fullname="/home/foo/bar/recursive2.c",line="11"},frame={level="1",addr="0x000107a4",func="foo",file="recursive2.c",fullname="/home/foo/bar/recursive2.c",line="14"}]
            """);
        var stack = r.Results["stack"]!;
        Assert.True(stack.IsList);
        var frames = stack.All("frame").ToList();
        Assert.Equal(2, frames.Count);
        Assert.Equal((int?)0, frames[0].Number("level"));
        Assert.Equal((int?)11, frames[0].Number("line"));
        Assert.Equal("foo", frames[1].Str("func"));
        Assert.Equal((ulong?)0x107a4, frames[1].Address("addr"));
        Assert.Equal("/home/foo/bar/recursive2.c", frames[1].Str("fullname"));
        Assert.Empty(stack.All("otro"));
    }

    [Fact]
    public void El_stack_list_variables_del_manual()
    {
        var r = MiParser.Parse("""
            ^done,variables=[{name="var2",value="1"},{name="recur",value="3"},{name="var3",value="7"},{name="recur2",value="2"}]
            """);
        var variables = r.Results["variables"]!.All().ToList();
        Assert.Equal(4, variables.Count);
        Assert.Equal("var2", variables[0].Str("name"));
        Assert.Equal("1", variables[0].Str("value"));
        Assert.Equal("recur2", variables[3].Str("name"));
        Assert.Equal("2", variables[3].Str("value"));
    }

    [Fact]
    public void El_var_create_del_manual()
    {
        var r = MiParser.Parse("""
            ^done,name="var3",numchild="3",value="0x00000000",type="struct _framedata",has_more="0"
            """);
        Assert.Equal("var3", r.Results.Str("name"));
        Assert.Equal((int?)3, r.Results.Number("numchild"));
        Assert.Equal("struct _framedata", r.Results.Str("type"));
        Assert.Equal((ulong?)0, r.Results.Address("value"));
        Assert.Equal("0", r.Results.Str("has_more"));
    }

    [Fact]
    public void El_var_list_children_del_manual()
    {
        var r = MiParser.Parse("""
            ^done,numchild="3",children=[child={name="var3.field1",exp="field1",numchild="0",type="int"},child={name="var3.field2",exp="field2",numchild="0",type="int"},child={name="var3.field3",exp="field3",numchild="0",type="int"}],has_more="0"
            """);
        var children = r.Results["children"]!.All("child").ToList();
        Assert.Equal(3, children.Count);
        Assert.Equal("var3.field1", children[0].Str("name"));
        Assert.Equal("field2", children[1].Str("exp"));
        Assert.Equal("int", children[2].Str("type"));
        Assert.Equal((int?)0, children[2].Number("numchild"));
    }

    [Fact]
    public void El_data_read_memory_bytes_del_manual()
    {
        var r = MiParser.Parse("""
            ^done,memory=[{begin="0x00010060",offset="0x00000000",end="0x00010061",contents="00"}]
            """);
        var block = Assert.Single(r.Results["memory"]!.All());
        Assert.Equal((ulong?)0x10060, block.Address("begin"));
        Assert.Equal((ulong?)0x10061, block.Address("end"));
        Assert.Equal("00", block.Str("contents"));
    }

    [Fact]
    public void El_thread_info_del_manual_anida_args()
    {
        var r = MiParser.Parse("""
            ^done,threads=[{id="2",target-id="Thread 0xb7e14b90 (LWP 21257)",frame={level="0",addr="0xffffe410",func="__kernel_vsyscall",args=[]},state="running"},{id="1",target-id="Thread 0xb7e156b0 (LWP 21254)",frame={level="0",addr="0x0804891f",func="foo",args=[{name="i",value="10"}],file="/tmp/a.c",fullname="/tmp/a.c",line="158"},state="running"}],current-thread-id="1"
            """);
        var threads = r.Results["threads"]!.All().ToList();
        Assert.Equal(2, threads.Count);
        Assert.Equal("running", threads[0].Str("state"));
        Assert.Equal("__kernel_vsyscall", threads[0]["frame"]!.Str("func"));

        var arg = Assert.Single(threads[1]["frame"]!["args"]!.All());
        Assert.Equal("i", arg.Str("name"));
        Assert.Equal("10", arg.Str("value"));
        Assert.Equal((int?)158, threads[1]["frame"]!.Number("line"));
    }

    [Fact]
    public void El_stopped_del_manual_con_senal()
    {
        var r = MiParser.Parse("""
            *stopped,reason="signal-received",signal-name="SIGSEGV",signal-meaning="Segmentation fault",frame={addr="0x00010740",func="main",args=[{name="a",value="1"},{name="b",value="9"}],file="a.c",fullname="/tmp/a.c",line="69"},thread-id="1",stopped-threads="all"
            """);
        Assert.Equal(MiRecordKind.ExecAsync, r.Kind);
        Assert.Equal("signal-received", r.Results.Str("reason"));
        Assert.Equal("SIGSEGV", r.Results.Str("signal-name"));
        Assert.Equal("Segmentation fault", r.Results.Str("signal-meaning"));
        var args = r.Results["frame"]!["args"]!.All().ToList();
        Assert.Equal(2, args.Count);
        Assert.Equal("b", args[1].Str("name"));
        Assert.Equal("9", args[1].Str("value"));
    }

    [Fact]
    public void Los_avisos_de_thread_created_y_selected()
    {
        var created = MiParser.Parse("""
            =thread-created,id="1",group-id="i1"
            """);
        Assert.Equal(MiRecordKind.NotifyAsync, created.Kind);
        Assert.Equal("thread-created", created.Class);
        Assert.Equal("1", created.Results.Str("id"));
        Assert.Equal("i1", created.Results.Str("group-id"));

        var selected = MiParser.Parse("""
            =thread-selected,id="4",frame={level="0",addr="0x00010740",func="main",args=[],file="a.c",fullname="/tmp/a.c",line="69"}
            """);
        Assert.Equal("thread-selected", selected.Class);
        Assert.Equal("4", selected.Results.Str("id"));
        Assert.Equal((int?)69, selected.Results["frame"]!.Number("line"));
    }

    [Fact]
    public void Running_asincrono_y_de_resultado()
    {
        var a = MiParser.Parse("""
            *running,thread-id="all"
            """);
        Assert.Equal(MiRecordKind.ExecAsync, a.Kind);
        Assert.Equal("running", a.Class);
        Assert.Equal("all", a.Results.Str("thread-id"));

        Assert.Equal(MiRecordKind.Result, MiParser.Parse("^running").Kind);
    }

    [Fact]
    public void El_mas_es_un_aviso_de_progreso()
    {
        var r = MiParser.Parse("""
            +download,section=".text",section-size="6668",total-size="9880"
            """);
        Assert.Equal(MiRecordKind.StatusAsync, r.Kind);
        Assert.Equal("download", r.Class);
        Assert.Equal(".text", r.Results.Str("section"));
        Assert.Equal((int?)6668, r.Results.Number("section-size"));
    }

    [Fact]
    public void El_data_disassemble_anida_linea_e_instrucciones()
    {
        var r = MiParser.Parse("""
            ^done,asm_insns=[src_and_asm_line={line="31",file="recursive2.c",fullname="/home/foo/recursive2.c",line_asm_insn=[{address="0x000107bc",func-name="main",offset="0",inst="mov 2, %o0"}]}]
            """);
        var line = Assert.Single(r.Results["asm_insns"]!.All("src_and_asm_line"));
        Assert.Equal((int?)31, line.Number("line"));
        var insn = Assert.Single(line["line_asm_insn"]!.All());
        Assert.Equal((ulong?)0x107bc, insn.Address("address"));
        Assert.Equal("mov 2, %o0", insn.Str("inst"));
    }

    // ---- valores: tuplas, listas, acceso por nombre ----

    [Fact]
    public void Tuplas_y_listas_vacias()
    {
        var r = MiParser.Parse("^done,t={},l=[]");
        var t = r.Results["t"]!;
        Assert.False(t.IsList);
        Assert.False(t.IsConst);
        Assert.Empty(t.Items);
        var l = r.Results["l"]!;
        Assert.True(l.IsList);
        Assert.Empty(l.Items);
        Assert.Null(t.Text);
    }

    [Fact]
    public void Una_lista_de_valores_no_lleva_nombre()
    {
        var r = MiParser.Parse("""^done,l=["a","b"]""");
        var l = r.Results["l"]!;
        Assert.True(l.IsList);
        Assert.Equal(2, l.Items.Count);
        Assert.Null(l.Items[0].Name);
        Assert.Equal("a", l.Items[0].Value.Text);
        Assert.Equal("b", l.Items[1].Value.Text);
        Assert.True(l.Items[0].Value.IsConst);
    }

    [Fact]
    public void Listas_anidadas()
    {
        var r = MiParser.Parse("""^done,m=[["a","b"],["c"]]""");
        var m = r.Results["m"]!;
        Assert.True(m.IsList);
        Assert.Equal(2, m.Items.Count);
        Assert.True(m.Items[0].Value.IsList);
        Assert.Equal("b", m.Items[0].Value.Items[1].Value.Text);
        Assert.Equal("c", Assert.Single(m.Items[1].Value.All()).Text);
    }

    [Fact]
    public void El_indice_da_el_primero_y_all_todos()
    {
        var r = MiParser.Parse("""
            ^done,a="uno",b="2",a="dos"
            """);
        Assert.Equal("uno", r.Results.Str("a"));
        Assert.Equal(new[] { "uno", "dos" }, r.Results.All("a").Select(v => v.Text).ToArray());
        Assert.Equal("2", r.Results.Str("b"));
        Assert.Null(r.Results["z"]);
        Assert.Null(r.Results.Str("z"));
        Assert.Null(r.Results.Number("z"));
    }

    [Fact]
    public void ToString_reescribe_el_valor()
    {
        var r = MiParser.Parse("""
            ^done,l=["a","b"],t={x="1"},c="txt"
            """);
        Assert.Equal("""{l=["a","b"],t={x="1"},c="txt"}""", r.Results.ToString());
    }

    // ---- cadenas de C: escapes y Quote ----

    [Fact]
    public void La_salida_del_programa_es_target()
    {
        var r = MiParser.Parse("""
            @"hola mundo\n"
            """);
        Assert.Equal(MiRecordKind.Target, r.Kind);
        Assert.Equal("hola mundo\n", r.Stream);
    }

    [Fact]
    public void Los_escapes_de_c_se_leyen()
    {
        var r = MiParser.Parse("""
            ~"a\nb\tc\"d\\e\r\a\b\f\v\e\x41"
            """);
        Assert.Equal("a\nb\tc\"d\\e\r\a\b\f\v\x001bA", r.Stream);
    }

    [Fact]
    public void Los_octales_forman_utf8()
    {
        var r = MiParser.Parse("""
            ~"caf\303\251"
            """);
        Assert.Equal("café", r.Stream);
    }

    [Fact]
    public void El_octal_cero_es_un_byte_nulo_dentro()
    {
        var r = MiParser.Parse("""
            ~"a\000b"
            """);
        Assert.Equal(3, r.Stream!.Length);
        Assert.Equal('a', r.Stream[0]);
        Assert.Equal('\0', r.Stream[1]);
        Assert.Equal('b', r.Stream[2]);
    }

    [Theory]
    [InlineData(@"D:\cosas uni\Sensores\x.elf")]
    [InlineData("comillas \"dentro\" y salto\n")]
    [InlineData("tab\tretorno\r\nfin")]
    [InlineData("acentos é ü y ")]
    [InlineData("")]
    public void Quote_y_ReadCString_hacen_ida_y_vuelta(string text)
    {
        string quoted = MiText.Quote(text);
        int pos = 0;
        Assert.Equal(text, MiText.ReadCString(quoted, ref pos));
        Assert.Equal(quoted.Length, pos);
    }

    [Fact]
    public void Quote_escapa_lo_justo()
    {
        Assert.Equal("\"a\"", MiText.Quote("a"));
        Assert.Equal("\"D:\\\\x.txt\"", MiText.Quote("D:\\x.txt"));
        Assert.Equal("\"\\\"\"", MiText.Quote("\""));
        Assert.Equal("\"a\\nb\\t\\\\c\"", MiText.Quote("a\nb\t\\c"));
        Assert.Throws<ArgumentNullException>(() => MiText.Quote(null!));
    }

    // ---- direcciones ----

    [Theory]
    [InlineData("0x400812d8", 0x400812d8UL)]
    [InlineData("0X400812D8", 0x400812d8UL)]
    [InlineData("1024", 1024UL)]
    [InlineData("0x40081234 <isrViento+4>", 0x40081234UL)]
    [InlineData(" 0x20 ", 0x20UL)]
    public void ParseAddress_lee_hex_decimal_y_con_simbolo(string s, ulong esperado)
    {
        Assert.Equal((ulong?)esperado, MiValue.ParseAddress(s));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("basura")]
    [InlineData("0x")]
    [InlineData("0xzz")]
    [InlineData("-4")]
    public void ParseAddress_basura_da_null(string? s)
    {
        Assert.Null(MiValue.ParseAddress(s));
    }

    // ---- líneas mal formadas ----

    [Theory]
    [InlineData("^done,a=")]
    [InlineData("^done,a=\"x")]
    [InlineData("{a=1}")]
    [InlineData("Warning: something")]
    [InlineData("")]
    [InlineData("12")]
    [InlineData("^")]
    [InlineData("^done,x")]
    [InlineData("~\"sin cerrar")]
    [InlineData("^done,a={b=\"1\"")]
    [InlineData("^done,l=[\"a\"")]
    public void Las_lineas_mal_formadas_lanzan_y_tryparse_da_null(string line)
    {
        Assert.Throws<FormatException>(() => MiParser.Parse(line));
        Assert.Null(MiParser.TryParse(line));
    }

    [Fact]
    public void TryParse_devuelve_el_registro()
    {
        var r = MiParser.TryParse("^done");
        Assert.NotNull(r);
        Assert.Equal("done", r.Class);
    }
}
