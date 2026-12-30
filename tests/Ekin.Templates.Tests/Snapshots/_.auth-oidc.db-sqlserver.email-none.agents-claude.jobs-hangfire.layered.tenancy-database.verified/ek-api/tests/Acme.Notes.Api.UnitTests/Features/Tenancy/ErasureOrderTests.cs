using Microsoft.EntityFrameworkCore;

namespace Acme.Notes.Api.UnitTests.Features.Tenancy;

public sealed class ErasureOrderTests
{
    [Fact]
    public void A_table_that_points_at_another_is_emptied_first_whatever_the_names()
    {
        // "Attachment" sorts before "Upload", and a NoAction key would refuse Upload's delete first.
        var order = Order(model =>
        {
            model.Entity<Upload>().HasKey(upload => upload.Id);
            model.Entity<Attachment>().HasKey(attachment => attachment.Id);
            model.Entity<Attachment>().HasOne<Upload>().WithMany().HasForeignKey(attachment => attachment.UploadId).OnDelete(DeleteBehavior.NoAction);
            model.Entity<Category>().HasKey(category => category.Id);
            model.Entity<Ticket>().HasKey(ticket => ticket.Id);
            model.Entity<Ticket>().HasOne<Category>().WithMany().HasForeignKey(ticket => ticket.CategoryId).OnDelete(DeleteBehavior.Restrict);
            model.Entity<Attachment>().HasOne<Ticket>().WithMany().HasForeignKey(attachment => attachment.TicketId).OnDelete(DeleteBehavior.Cascade);
        });

        Assert.True(order.IndexOf(nameof(Attachment)) < order.IndexOf(nameof(Upload)));
        Assert.True(order.IndexOf(nameof(Attachment)) < order.IndexOf(nameof(Ticket)));
        Assert.True(order.IndexOf(nameof(Ticket)) < order.IndexOf(nameof(Category)));
        Assert.Equal(4, order.Count);
    }

    [Fact]
    public void Tables_that_do_not_depend_on_each_other_keep_name_order()
    {
        var order = Order(model =>
        {
            model.Entity<Upload>().HasKey(upload => upload.Id);
            model.Entity<Category>().HasKey(category => category.Id);
        });

        Assert.Equal([nameof(Category), nameof(Upload)], order);
    }

    [Fact]
    public void A_table_that_points_at_itself_or_a_cycle_still_gets_every_table()
    {
        var order = Order(model =>
        {
            model.Entity<Category>().HasKey(category => category.Id);
            model.Entity<Category>().HasOne<Category>().WithMany().HasForeignKey(category => category.ParentId);
            model.Entity<Upload>().HasKey(upload => upload.Id);
            model.Entity<Ticket>().HasKey(ticket => ticket.Id);
            model.Entity<Ticket>().HasOne<Upload>().WithMany().HasForeignKey(ticket => ticket.UploadId);
            model.Entity<Upload>().HasOne<Ticket>().WithMany().HasForeignKey(upload => upload.TicketId);
        });

        Assert.Equal([nameof(Category), nameof(Ticket), nameof(Upload)], order);
    }

    private static List<string> Order(Action<ModelBuilder> build)
    {
        var model = new ModelBuilder();
        build(model);
        var tenantOwned = model.FinalizeModel().GetEntityTypes().Where(entity => typeof(ITenantOwned).IsAssignableFrom(entity.ClrType));
        return [.. DataDeletion.ErasureOrder(tenantOwned).Select(entity => entity.ClrType.Name)];
    }

    private sealed class Upload : ITenantOwned
    {
        public Guid Id { get; set; }

        public Guid OrganizationId { get; set; }

        public Guid? TicketId { get; set; }
    }

    private sealed class Attachment : ITenantOwned
    {
        public Guid Id { get; set; }

        public Guid OrganizationId { get; set; }

        public Guid UploadId { get; set; }

        public Guid TicketId { get; set; }
    }

    private sealed class Ticket : ITenantOwned
    {
        public Guid Id { get; set; }

        public Guid OrganizationId { get; set; }

        public Guid? CategoryId { get; set; }

        public Guid? UploadId { get; set; }
    }

    private sealed class Category : ITenantOwned
    {
        public Guid Id { get; set; }

        public Guid OrganizationId { get; set; }

        public Guid? ParentId { get; set; }
    }
}
