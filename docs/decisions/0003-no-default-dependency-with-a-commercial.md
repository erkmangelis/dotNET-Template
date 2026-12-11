# 0003. No default dependency with a commercial licence

- Date: 2026-10-29
- Status: accepted
- Why, at length: [r06-files-documents.md](../learning/r06-files-documents.md)

## Context

Several popular .NET libraries moved to commercial licences (MediatR, AutoMapper, MassTransit 9, some PDF and Excel libraries). A template spreads its choices to every project made from it.

## Decision

No package that needs a paid licence for commercial use is added by default. Library picks are checked by licence first (R06 chose MiniExcel and PdfPig; R09 chose Wolverine).

## Consequences

Some features use less famous libraries or hand-written code. Exceptions are named and documented: Hot Chocolate's Nitro dependency (0011) is free but not OSI-approved.
