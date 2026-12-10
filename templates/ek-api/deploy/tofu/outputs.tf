output "ipv4_address" {
  description = "Point var.domain's DNS A record here."
  value       = hcloud_primary_ip.server.ip_address
}

output "ssh" {
  description = "Log in to the server."
  value       = "ssh root@${hcloud_primary_ip.server.ip_address}"
}

output "kubeconfig" {
  description = "Copy the cluster's kubeconfig to this machine; then use kubectl and helm against it."
  value       = "ssh root@${hcloud_primary_ip.server.ip_address} cat /etc/rancher/k3s/k3s.yaml | sed 's/127.0.0.1/${hcloud_primary_ip.server.ip_address}/' > ~/.kube/${var.name}.yaml"
}

output "bootstrap_log" {
  description = "Follow the first boot: k3s, PostgreSQL and the app."
  value       = "ssh root@${hcloud_primary_ip.server.ip_address} tail -f /var/log/app-bootstrap.log"
}
