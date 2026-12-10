terraform {
  # OpenTofu (MPL-2.0). The files are also valid Terraform, but the template is tested with OpenTofu.
  required_version = ">= 1.10"

  required_providers {
    hcloud = {
      source  = "hetznercloud/hcloud"
      version = "~> 1.71"
    }
  }
}

provider "hcloud" {
  token = var.hcloud_token
}
