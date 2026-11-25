# Sample Rego policies for the OPA evaluation integration test (Requirement 16.1).
#
# The package name matches the rule sets OpaPolicyEngine queries via `opa eval`
# (data.terraform.deny / data.terraform.warn). Conftest picks the same rules up
# through --all-namespaces.
#
# Messages are emitted as objects so the engine can read severity/resource
# metadata: deny -> hard-mandatory, warn -> advisory.
#
# `import rego.v1` keeps the syntax valid on both OPA 0.59+ and OPA 1.x.
package terraform

import rego.v1

# Hard-mandatory: S3 buckets must declare server-side encryption.
deny contains msg if {
	some i
	rc := input.resource_changes[i]
	rc.type == "aws_s3_bucket"
	not rc.change.after.server_side_encryption_configuration
	msg := {
		"msg": sprintf("S3 bucket %s must enable server-side encryption", [rc.address]),
		"severity": "hard-mandatory",
		"resource": rc.address,
	}
}

# Advisory: every resource should carry an Owner tag.
warn contains msg if {
	some i
	rc := input.resource_changes[i]
	not rc.change.after.tags.Owner
	msg := {
		"msg": sprintf("Resource %s is missing an Owner tag", [rc.address]),
		"severity": "advisory",
		"resource": rc.address,
	}
}
