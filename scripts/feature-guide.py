#!/usr/bin/env python3
"""Writes the code from a generated project's docs/add-a-feature.md into that project, as a reader
following the guide would, so acceptance.sh can build it and run its tests.

Usage: feature-guide.py <project folder> <project name>
"""
import pathlib
import re
import sys

root, name = pathlib.Path(sys.argv[1]), sys.argv[2]
api = root / "src" / f"{name}.Api"
tests = next((root / "tests").glob("*.IntegrationTests"))
feature = api / "Features" / "Notes"
feature.mkdir(parents=True, exist_ok=True)
guide = (root / "docs" / "add-a-feature.md").read_text()


def add_global_usings(path, namespaces):
    lines = path.read_text().splitlines()
    usings = {line for line in lines if line.startswith("global using")}
    usings |= {f"global using {ns};" for ns in namespaces}
    others = [line for line in lines if line and not line.startswith("global using")]
    ordered = sorted(usings, key=lambda line: line.rstrip(";").lower())
    path.write_text("\n".join(others + ordered) + "\n")


# The global usings the guide asks for, in the API and in the tests.
asked = set(re.findall(r"`global using ([\w.]+);`", guide))
add_global_usings(api / "GlobalUsings.cs", asked)
add_global_usings(tests / "GlobalUsings.cs", {ns for ns in asked if ns.endswith(".Features.Notes")})


def usings_for(code):
    found = []
    if "[Required]" in code or "StringLength" in code:
        found.append("System.ComponentModel.DataAnnotations")
    if "ClaimsPrincipal" in code:
        found.append("System.Security.Claims")
    if "IAuthorization" in code or "AuthorizationHandler" in code:
        found.append("Microsoft.AspNetCore.Authorization")
    if "Results<" in code:
        found.append("Microsoft.AspNetCore.Http.HttpResults")
    if "IEntityTypeConfiguration" in code or "AnyAsync" in code:
        found.append("Microsoft.EntityFrameworkCore")
    if "EntityTypeBuilder" in code:
        found.append("Microsoft.EntityFrameworkCore.Metadata.Builders")
    found.sort(key=lambda ns: (not ns.startswith("System"), ns))
    return "".join(f"using {ns};\n" for ns in found) + ("\n" if found else "")


def write(path, namespace, code):
    path.write_text(usings_for(code) + f"namespace {namespace};\n\n" + code)


notes_ns = f"{name}.Api.Features.Notes"
placed = 0
for code in re.findall(r"```csharp\n(.*?)```", guide, re.S):
    first = code.strip().splitlines()[0]
    placed += 1
    if "class Note :" in first:
        write(feature / "Note.cs", notes_ns, code)
    elif "NoteConfiguration" in first:
        write(api / "Data" / "NoteConfiguration.cs", f"{name}.Api.Data", code)
    elif first.startswith("public DbSet"):
        context = api / "Data" / "AppDbContext.cs"
        context.write_text(re.sub(r"\n\{\n", "\n{\n    " + first + "\n\n", context.read_text(), count=1))
    elif "interface INoteStore" in first:
        write(feature / "INoteStore.cs", notes_ns, code)
    elif "InMemoryNoteStore" in first:
        write(feature / "InMemoryNoteStore.cs", notes_ns, code)
    elif "CreateNoteRequest" in first:
        write(feature / "NoteContracts.cs", notes_ns, code)
    elif "class NoteEndpoints" in first:
        write(feature / "NoteEndpoints.cs", notes_ns, code)
    elif "class NoteService" in first:
        write(feature / "NoteService.cs", notes_ns, code)
    elif "class NotePolicies" in first:
        write(feature / "NoteAuthorization.cs", notes_ns, code)
    elif first.startswith("builder.Services.AddNotes"):
        program = api / "Program.cs"
        text = program.read_text()
        text = text.replace("var app = builder.Build();", "builder.Services.AddNotes();\n\nvar app = builder.Build();", 1)
        text = text.replace("// var v1 = app.NewVersionedApi()", "var v1 = app.NewVersionedApi()")
        text = text.replace("// v1.MapOrderEndpoints();", "v1.MapNoteEndpoints();")
        program.write_text(text)
    elif "class NoteTests" in first:
        (tests / "GuideNoteTests.cs").write_text(
            "using System.Net;\nusing System.Net.Http.Json;\n\n"
            f"namespace {name}.Api.IntegrationTests;\n\n" + code.replace("class NoteTests", "class GuideNoteTests"))
    elif first.startswith("[Fact]"):
        body = "\n".join("    " + line if line else line for line in code.rstrip("\n").split("\n"))
        (tests / "GuideTenancyTests.cs").write_text(
            "using System.Net;\nusing System.Net.Http.Json;\n\n"
            f"namespace {name}.Api.IntegrationTests;\n\n"
            f"public sealed class GuideTenancyTests(ApiFactory api)\n{{\n{body}\n}}\n")
    else:
        sys.exit(f"feature-guide.py does not know where this snippet goes: {first}")

print(f"placed {placed} snippets from docs/add-a-feature.md")
