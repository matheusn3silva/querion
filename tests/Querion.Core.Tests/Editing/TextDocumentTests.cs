using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Editing;

namespace Querion.Core.Tests.Editing;

[TestClass]
public sealed class TextDocumentTests
{
    [TestMethod]
    public void Escreve_no_lugar_da_selecao()
    {
        var document = Create("SELECT a FROM t", 0, 7, 0, 8);
        document.Insert("b, c");
        Assert.AreEqual("SELECT b, c FROM t", document.Text);
        Assert.AreEqual(new TextPosition(0, 11), document.Caret);
        Assert.IsFalse(document.HasSelection);
    }

    [TestMethod]
    [DataRow("a\nb\nc")]
    [DataRow("a\r\nb\r\nc")]
    [DataRow("a\rb\rc")]
    public void Cola_texto_com_qualquer_quebra_de_linha(string text)
    {
        var document = Create("xy", 0, 1, 0, 1);
        document.Insert(text);
        Assert.AreEqual("xa\r\nb\r\ncy", document.Text);
        Assert.AreEqual(new TextPosition(2, 1), document.Caret);
    }

    [TestMethod]
    public void Apaga_selecao_de_varias_linhas()
    {
        var document = Create("abc\r\ndef\r\nghi", 2, 1, 0, 1);
        Assert.AreEqual("bc\r\ndef\r\ng", document.SelectedText);
        document.DeleteBackward(word: false);
        Assert.AreEqual("ahi", document.Text);
    }

    [TestMethod]
    public void Apaga_junta_linhas_e_respeita_o_inicio_e_o_fim()
    {
        var document = Create("ab\r\ncd", 1, 0, 1, 0);
        document.DeleteBackward(word: false);
        Assert.AreEqual("abcd", document.Text);
        document.MoveTo(default, extend: false);
        document.DeleteBackward(word: false);
        document.MoveTo(document.End, extend: false);
        document.DeleteForward(word: true);
        Assert.AreEqual("abcd", document.Text);
    }

    [TestMethod]
    public void Emoji_conta_como_uma_letra()
    {
        var document = Create("a😀b", 0, 3, 0, 3);
        document.DeleteBackward(word: false);
        Assert.AreEqual("ab", document.Text);
    }

    [TestMethod]
    public void Desfaz_por_palavra_e_refaz()
    {
        var document = new TextDocument();
        foreach (var character in "SELECT 1") document.Insert(character.ToString());
        document.Undo();
        Assert.AreEqual("SELECT", document.Text);
        document.Undo();
        Assert.AreEqual("", document.Text);
        document.Redo();
        document.Redo();
        Assert.AreEqual("SELECT 1", document.Text);
        Assert.IsFalse(document.CanRedo);
    }

    [TestMethod]
    public void Desfazer_devolve_a_selecao()
    {
        var document = Create("abc\r\ndef", 0, 1, 1, 2);
        document.Insert("x");
        document.Undo();
        Assert.AreEqual("abc\r\ndef", document.Text);
        Assert.AreEqual("bc\r\nde", document.SelectedText);
    }

    [TestMethod]
    public void Edicoes_ao_acaso_sempre_podem_ser_desfeitas()
    {
        var random = new Random(42);
        for (var round = 0; round < 200; round++)
        {
            var document = new TextDocument { Text = "SELECT *\r\nFROM t\r\n\r\nWHERE x = 'a'" };
            var original = document.Text;
            for (var i = 0; i < 40; i++)
            {
                document.MoveTo(new TextPosition(random.Next(6), random.Next(12)), extend: random.Next(3) == 0);
                switch (random.Next(8))
                {
                    case 0: document.Insert("a"); break;
                    case 1: document.Insert("x\ny\n"); break;
                    case 2: document.InsertNewLine(); break;
                    case 3: document.DeleteBackward(word: false); break;
                    case 4: document.DeleteForward(word: true); break;
                    case 5: document.IndentSelection(); break;
                    case 6: document.UnindentSelection(); break;
                    default: document.DeleteBackward(word: true); break;
                }
            }

            var final = document.Text;
            while (document.CanUndo) document.Undo();
            Assert.AreEqual(original, document.Text);
            while (document.CanRedo) document.Redo();
            Assert.AreEqual(final, document.Text);
        }
    }

    [TestMethod]
    public void Nova_linha_repete_o_recuo()
    {
        var document = Create("    AND x = 1", 0, 13, 0, 13);
        document.InsertNewLine();
        Assert.AreEqual("    AND x = 1\r\n    ", document.Text);
    }

    [TestMethod]
    public void Recua_e_volta_as_linhas_selecionadas()
    {
        var document = Create("a\r\n\r\nb\r\nc", 0, 0, 3, 0);
        document.IndentSelection();
        Assert.AreEqual("    a\r\n\r\n    b\r\nc", document.Text);
        document.UnindentSelection();
        Assert.AreEqual("a\r\n\r\nb\r\nc", document.Text);
    }

    [TestMethod]
    public void Anda_e_seleciona_por_palavra()
    {
        var document = new TextDocument { Text = "SELECT @id, t.Nome" };
        Assert.AreEqual(7, document.FindNextWord(default).Column);
        Assert.AreEqual(10, document.FindNextWord(new TextPosition(0, 7)).Column);
        Assert.AreEqual(14, document.FindWordStart(document.End).Column);
        document.SelectWord(new TextPosition(0, 8));
        Assert.AreEqual("@id", document.SelectedText);
    }

    private static TextDocument Create(string text, int anchorLine, int anchorColumn, int caretLine, int caretColumn)
    {
        var document = new TextDocument { Text = text };
        document.MoveTo(new TextPosition(anchorLine, anchorColumn), extend: false);
        document.MoveTo(new TextPosition(caretLine, caretColumn), extend: true);
        return document;
    }
}
