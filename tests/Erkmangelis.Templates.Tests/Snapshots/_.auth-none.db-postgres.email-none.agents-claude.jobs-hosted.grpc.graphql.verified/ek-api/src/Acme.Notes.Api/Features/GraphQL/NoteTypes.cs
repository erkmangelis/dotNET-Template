using HotChocolate.Data.Filters;
using HotChocolate.Data.Sorting;
using HotChocolate.Types;

namespace Acme.Notes.Api.Features.GraphQL;

/// <summary>
/// A note as GraphQL clients see it. Fields are bound one by one, so the owner, organization and
/// deletion columns never show up in the schema, in filters or in sorts, even after an entity
/// change adds a property.
/// </summary>
internal sealed class NoteType : ObjectType<Note>
{
    protected override void Configure(IObjectTypeDescriptor<Note> descriptor)
    {
        descriptor.Name("Note");
        descriptor.BindFieldsExplicitly();
        descriptor.Field(note => note.Id).Type<NonNullType<UuidType>>();
        descriptor.Field(note => note.Title);
        descriptor.Field(note => note.Content);
        descriptor.Field(note => note.CreatedAt);
        descriptor.Field(note => note.UpdatedAt);
        descriptor.Field(note => note.Version)
            .Type<NonNullType<LongType>>()
            .Description("Changes on every save: send it back with an update or delete so it cannot overwrite someone else's change.");
    }
}

/// <summary>The query root: <see cref="NoteQueries"/>'s methods are its fields.</summary>
internal sealed class NoteQueryType : ObjectType<NoteQueries>
{
    protected override void Configure(IObjectTypeDescriptor<NoteQueries> descriptor) => descriptor.Name(OperationTypeNames.Query);
}

/// <summary>The mutation root: <see cref="NoteMutations"/>'s methods are its fields.</summary>
internal sealed class NoteMutationType : ObjectType<NoteMutations>
{
    protected override void Configure(IObjectTypeDescriptor<NoteMutations> descriptor) => descriptor.Name(OperationTypeNames.Mutation);
}

/// <summary>What clients may filter notes by: the same fields as the REST list, and no others.</summary>
internal sealed class NoteFilterType : FilterInputType<Note>
{
    protected override void Configure(IFilterInputTypeDescriptor<Note> descriptor)
    {
        descriptor.Name("NoteFilter");
        descriptor.BindFieldsExplicitly();
        descriptor.AllowAnd().AllowOr();
        descriptor.Field(note => note.Title);
        descriptor.Field(note => note.CreatedAt);
        descriptor.Field(note => note.UpdatedAt);
    }
}

/// <summary>What clients may sort notes by: the same fields as the REST list's <c>sort</c>.</summary>
internal sealed class NoteSortType : SortInputType<Note>
{
    protected override void Configure(ISortInputTypeDescriptor<Note> descriptor)
    {
        descriptor.Name("NoteSort");
        descriptor.BindFieldsExplicitly();
        descriptor.Field(note => note.Title);
        descriptor.Field(note => note.CreatedAt);
        descriptor.Field(note => note.UpdatedAt);
    }
}
