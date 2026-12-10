# One Hetzner Cloud server running k3s, with PostgreSQL run by CloudNativePG on a separate volume,
# Traefik with Let's Encrypt in front, and the app's Helm chart. See docs/infrastructure.md.

# The address stays when the server is replaced, so DNS keeps pointing at the app.
resource "hcloud_primary_ip" "server" {
  name          = var.name
  type          = "ipv4"
  location      = var.location
  assignee_type = "server"
  auto_delete   = false
}

resource "hcloud_ssh_key" "admin" {
  name       = var.name
  public_key = var.ssh_public_key
}

resource "hcloud_firewall" "server" {
  name = var.name

  # SSH and the Kubernetes API, from the admins' addresses only.
  rule {
    direction  = "in"
    protocol   = "tcp"
    port       = "22"
    source_ips = var.admin_cidrs
  }

  rule {
    direction  = "in"
    protocol   = "tcp"
    port       = "6443"
    source_ips = var.admin_cidrs
  }

  # HTTP (Let's Encrypt's challenge) and HTTPS, from everyone.
  rule {
    direction  = "in"
    protocol   = "tcp"
    port       = "80"
    source_ips = ["0.0.0.0/0", "::/0"]
  }

  rule {
    direction  = "in"
    protocol   = "tcp"
    port       = "443"
    source_ips = ["0.0.0.0/0", "::/0"]
  }

  rule {
    direction  = "in"
    protocol   = "icmp"
    source_ips = ["0.0.0.0/0", "::/0"]
  }
}

# PostgreSQL's data lives here, so replacing the server keeps the database.
resource "hcloud_volume" "data" {
  name     = "${var.name}-data"
  size     = var.volume_size
  location = var.location
  format   = "ext4"

  lifecycle {
    prevent_destroy = true
  }
}

resource "hcloud_server" "server" {
  name         = var.name
  server_type  = var.server_type
  image        = var.image
  location     = var.location
  ssh_keys     = [hcloud_ssh_key.admin.id]
  firewall_ids = [hcloud_firewall.server.id]

  public_net {
    ipv4_enabled = true
    ipv4         = hcloud_primary_ip.server.id
    ipv6_enabled = true
  }

  user_data = templatefile("${path.module}/cloud-init.yaml.tftpl", {
    name                   = var.name
    public_ip              = hcloud_primary_ip.server.ip_address
    volume_device          = hcloud_volume.data.linux_device
    k3s_version            = var.k3s_version
    cloudnative_pg_version = var.cloudnative_pg_version
    postgres_image         = var.postgres_image
    database_size          = var.volume_size - 2
    domain                 = var.domain
    acme_email             = var.acme_email
    chart                  = var.chart
    chart_version          = var.chart_version
    image_repository       = var.image_repository
    registry_username      = var.registry_username
    registry_token         = var.registry_token
    app_settings           = var.app_settings
  })

  # A changed cloud-init only applies to a new server: replace it on purpose with
  # `tofu apply -replace=hcloud_server.server`. Upgrade the app in the cluster instead (see
  # docs/infrastructure.md).
  lifecycle {
    ignore_changes = [user_data, image]
  }
}

resource "hcloud_volume_attachment" "data" {
  volume_id = hcloud_volume.data.id
  server_id = hcloud_server.server.id
  automount = false
}
