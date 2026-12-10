variable "hcloud_token" {
  description = "A Hetzner Cloud API token with read and write access (Console > Security > API tokens). Set it as TF_VAR_hcloud_token, never in a file."
  type        = string
  sensitive   = true
}

variable "name" {
  description = "The name for the server, firewall, volume and the Helm release."
  type        = string
  default     = "ek-app-slug"
}

variable "location" {
  description = "Hetzner location: nbg1, fsn1 or hel1 (EU), ash or hil (US), sin (Asia)."
  type        = string
  default     = "nbg1"
}

variable "server_type" {
  description = "Server type. cx23 (2 vCPU, 4 GB) runs k3s, PostgreSQL and the app; pick a larger one for real traffic."
  type        = string
  default     = "cx23"
}

variable "image" {
  description = "The server's operating system."
  type        = string
  default     = "ubuntu-24.04"
}

variable "ssh_public_key" {
  description = "Your SSH public key (the contents of ~/.ssh/id_ed25519.pub). Passwords are turned off."
  type        = string
}

variable "admin_cidrs" {
  description = "Addresses that may reach SSH (22) and the Kubernetes API (6443), such as [\"203.0.113.7/32\"]. Everyone else reaches only 80 and 443."
  type        = list(string)

  validation {
    condition     = length(var.admin_cidrs) > 0 && !contains(var.admin_cidrs, "0.0.0.0/0")
    error_message = "List at least one address, and not 0.0.0.0/0: SSH and the Kubernetes API must not be open to everyone."
  }
}

variable "volume_size" {
  description = "Size in GB of the volume that holds PostgreSQL's data; it outlives the server."
  type        = number
  default     = 20
}

variable "domain" {
  description = "The API's host name, such as api.example.com. Point its DNS A record at the server's address (an output) after the first apply."
  type        = string
}

variable "acme_email" {
  description = "Email for Let's Encrypt, which issues the TLS certificate for var.domain."
  type        = string
}

variable "image_repository" {
  description = "The app's image as the Container workflow publishes it: ghcr.io/<owner>/<repo>. The migrator and worker images are found next to it."
  type        = string
}

variable "chart" {
  description = "The app's Helm chart as an OCI reference, as the Container workflow publishes it: oci://ghcr.io/<owner>/charts/ek-app-slug."
  type        = string
}

variable "chart_version" {
  description = "The chart version the first boot installs; the image tag is the chart's appVersion. Later upgrades go through kubectl (docs/infrastructure.md)."
  type        = string
}

variable "registry_username" {
  description = "A GitHub user that may read the private images and chart. Leave empty for public ones."
  type        = string
  default     = ""
}

variable "registry_token" {
  description = "A GitHub token with read:packages for that user. Set it as TF_VAR_registry_token."
  type        = string
  default     = ""
  sensitive   = true
}

variable "app_settings" {
  description = "Further app settings for the app's Secret, one environment variable each (see deploy/helm values.yaml). The connection string to PostgreSQL is added for you."
  type        = map(string)
  default     = {}
  sensitive   = true
}

variable "k3s_version" {
  description = "The k3s release to install."
  type        = string
  default     = "v1.36.7+k3s1"
}

variable "cloudnative_pg_version" {
  description = "The CloudNativePG operator release, which runs PostgreSQL."
  type        = string
  default     = "1.30.2"
}

variable "postgres_image" {
  description = "The PostgreSQL image CloudNativePG runs."
  type        = string
#if (UseGeo)
  # CloudNativePG's PostGIS image, on PostgreSQL 18.
  default = "ghcr.io/cloudnative-pg/postgis:18-3-standard-trixie"
#else
  # CloudNativePG's standard PostgreSQL 18 image (with common extensions).
  default = "ghcr.io/cloudnative-pg/postgresql:18-standard-trixie"
#endif
}
