using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

/// <summary>检查指定 AOITest 工程的自研 C# 格式、访问级别、基础命名与中文职责注释。</summary>
internal static class Program
{
    private static readonly CSharpParseOptions Options = new(LanguageVersion.CSharp9, preprocessorSymbols: new[] { "UNITY_EDITOR" });

    private static int Main(string[] args)
    {
        bool fix = args.Contains("--fix");
        string root = args.FirstOrDefault(a => !a.StartsWith("--")) ?? Directory.GetCurrentDirectory();
        string[] directories = { Path.Combine(root, "Assets/AOITest"), Path.Combine(root, "Assets/Editor/AOITest") };
        string[] files = directories.Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Contains("Vendor")).OrderBy(f => f).ToArray();
        if (files.Length == 0)
        {
            Console.Error.WriteLine("No owned C# files found; refusing empty pass.");
            return 2;
        }

        int errors = 0;
        foreach (string file in files)
        {
            string original = File.ReadAllText(file);
            SyntaxNode syntax = CSharpSyntaxTree.ParseText(original, Options).GetRoot();
            if (syntax.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
            {
                Console.Error.WriteLine(file + ": parse error");
                errors++;
                continue;
            }

            SyntaxNode revised = new StyleRewriter().Visit(syntax)!;
            string formatted = revised.NormalizeWhitespace("    ", "\n").ToFullString().TrimEnd() + "\n";
            if (fix)
            {
                File.WriteAllText(file, formatted);
            }
            else if (original != formatted)
            {
                Console.Error.WriteLine(file + ": formatting, braces or explicit accessibility violation");
                errors++;
            }

            foreach (FieldDeclarationSyntax field in revised.DescendantNodes().OfType<FieldDeclarationSyntax>())
            {
                bool constant = field.Modifiers.Any(SyntaxKind.ConstKeyword);
                bool isPrivate = field.Modifiers.Any(SyntaxKind.PrivateKeyword);
                foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables)
                {
                    string name = variable.Identifier.ValueText;
                    if ((constant && !char.IsUpper(name[0])) || (!constant && isPrivate && !char.IsLower(name[0])))
                    {
                        Console.Error.WriteLine(file + ": field naming violation: " + name);
                        errors++;
                    }
                }
            }

            foreach (MemberDeclarationSyntax member in revised.DescendantNodes().OfType<MemberDeclarationSyntax>())
            {
                string? name = member switch
                {
                    MethodDeclarationSyntax method => method.Identifier.ValueText,
                    PropertyDeclarationSyntax property => property.Identifier.ValueText,
                    BaseTypeDeclarationSyntax typeDeclaration => typeDeclaration.Identifier.ValueText,
                    _ => null
                };
                // Mirage 测试替身必须保留第三方 API 的 transform 属性名称。
                bool vendorContract = file.EndsWith("MirageShell.cs", StringComparison.Ordinal) && name == "transform";
                if (!vendorContract && !string.IsNullOrEmpty(name) && !char.IsUpper(name[0]))
                {
                    Console.Error.WriteLine(file + ": member naming violation: " + name);
                    errors++;
                }
            }

            foreach (BaseTypeDeclarationSyntax type in revised.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                string trivia = type.GetLeadingTrivia().ToFullString();
                if (!trivia.Contains("<summary>") || !trivia.Any(c => c >= '\u4e00' && c <= '\u9fff'))
                {
                    Console.Error.WriteLine(file + ": missing Chinese XML responsibility comment for " + type.Identifier);
                    errors++;
                }
            }
        }

        Console.WriteLine($"Owned C# files: {files.Length}; violations: {errors}");
        return errors == 0 ? 0 : 1;
    }
}

/// <summary>为自研代码补全显式访问级别与控制语句的块，不修改逻辑表达式。</summary>
internal sealed class StyleRewriter : CSharpSyntaxRewriter
{
    private static bool HasAccess(SyntaxTokenList modifiers) =>
        modifiers.Any(t => t.IsKind(SyntaxKind.PublicKeyword) || t.IsKind(SyntaxKind.PrivateKeyword) ||
            t.IsKind(SyntaxKind.ProtectedKeyword) || t.IsKind(SyntaxKind.InternalKeyword));

    private static T AddAccess<T>(T node, SyntaxTokenList modifiers, Func<T, SyntaxTokenList, T> update) where T : MemberDeclarationSyntax
    {
        if (HasAccess(modifiers) || node.Parent is InterfaceDeclarationSyntax)
        {
            return node;
        }

        SyntaxKind access = node is BaseTypeDeclarationSyntax && node.Parent is BaseNamespaceDeclarationSyntax
            ? SyntaxKind.InternalKeyword : SyntaxKind.PrivateKeyword;
        SyntaxTriviaList leading = node.GetLeadingTrivia();
        node = (T)node.WithoutLeadingTrivia();
        // The modifier list is taken from the stripped node to avoid duplicated trivia.
        SyntaxTokenList bare = modifiers.Count > 0 ? modifiers.Replace(modifiers[0], modifiers[0].WithLeadingTrivia(default(SyntaxTriviaList))) : modifiers;
        return (T)update(node, bare.Insert(0, SyntaxFactory.Token(access))).WithLeadingTrivia(leading);
    }

    private static StatementSyntax Block(StatementSyntax statement)
    {
        return statement is BlockSyntax ? statement : SyntaxFactory.Block(statement);
    }

    public override SyntaxNode? VisitIfStatement(IfStatementSyntax node)
    {
        var value = (IfStatementSyntax)base.VisitIfStatement(node)!;
        return value.WithStatement(Block(value.Statement));
    }

    public override SyntaxNode? VisitElseClause(ElseClauseSyntax node)
    {
        var value = (ElseClauseSyntax)base.VisitElseClause(node)!;
        return value.Statement is IfStatementSyntax ? value : value.WithStatement(Block(value.Statement));
    }

    public override SyntaxNode? VisitForStatement(ForStatementSyntax node)
    {
        var value = (ForStatementSyntax)base.VisitForStatement(node)!;
        return value.WithStatement(Block(value.Statement));
    }

    public override SyntaxNode? VisitForEachStatement(ForEachStatementSyntax node)
    {
        var value = (ForEachStatementSyntax)base.VisitForEachStatement(node)!;
        return value.WithStatement(Block(value.Statement));
    }

    public override SyntaxNode? VisitWhileStatement(WhileStatementSyntax node)
    {
        var value = (WhileStatementSyntax)base.VisitWhileStatement(node)!;
        return value.WithStatement(Block(value.Statement));
    }

    public override SyntaxNode? VisitDoStatement(DoStatementSyntax node)
    {
        var value = (DoStatementSyntax)base.VisitDoStatement(node)!;
        return value.WithStatement(Block(value.Statement));
    }

    public override SyntaxNode? VisitFieldDeclaration(FieldDeclarationSyntax node) =>
        AddAccess((FieldDeclarationSyntax)base.VisitFieldDeclaration(node)!, node.Modifiers, (n, m) => n.WithModifiers(m));

    public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
    {
        var value = (MethodDeclarationSyntax)base.VisitMethodDeclaration(node)!;
        if (node.Parent is InterfaceDeclarationSyntax || node.ExplicitInterfaceSpecifier != null)
        {
            return value;
        }
        return AddAccess(value, value.Modifiers, (n, m) => n.WithModifiers(m));
    }

    public override SyntaxNode? VisitPropertyDeclaration(PropertyDeclarationSyntax node)
    {
        var value = (PropertyDeclarationSyntax)base.VisitPropertyDeclaration(node)!;
        if (node.Parent is InterfaceDeclarationSyntax || node.ExplicitInterfaceSpecifier != null)
        {
            return value;
        }
        return AddAccess(value, value.Modifiers, (n, m) => n.WithModifiers(m));
    }

    public override SyntaxNode? VisitConstructorDeclaration(ConstructorDeclarationSyntax node)
    {
        var value = (ConstructorDeclarationSyntax)base.VisitConstructorDeclaration(node)!;
        return value.Modifiers.Any(SyntaxKind.StaticKeyword) ? value : AddAccess(value, value.Modifiers, (n, m) => n.WithModifiers(m));
    }

    public override SyntaxNode? VisitClassDeclaration(ClassDeclarationSyntax node)
    {
        var value = (ClassDeclarationSyntax)base.VisitClassDeclaration(node)!;
        if (!HasAccess(value.Modifiers))
        {
            SyntaxKind access = node.Parent is BaseNamespaceDeclarationSyntax || node.Parent is CompilationUnitSyntax
                ? SyntaxKind.InternalKeyword : SyntaxKind.PrivateKeyword;
            SyntaxTriviaList leading = value.GetLeadingTrivia();
            value = value.WithoutLeadingTrivia();
            value = value.WithModifiers(value.Modifiers.Insert(0, SyntaxFactory.Token(access))).WithLeadingTrivia(leading);
        }
        return value;
    }
}
