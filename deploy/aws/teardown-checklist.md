# AWS EC2 Teardown Checklist (Zero Lingering Cost)

Target topology is cost-capped (~$1.00–$1.50/hr while running: 3x `c6i.xlarge` gateways + 3x `c6i.large`/`c6i.xlarge` load generators + 1x `c6i.xlarge` Redis/Postgres, single AZ, single public subnet, **no NAT Gateway, no ALB, no RDS**).

Run through every item below immediately after copying `results/*.csv` and `results/*_summary.json` off the load-generator instances:

1. **Copy benchmark artifacts to local repo:**
   ```bash
   scp -i key.pem ubuntu@<loadgen-ip>:~/chat-system/results/* ./results/
   ```

2. **Terminate all EC2 instances (gateways, load generators, infra):**
   ```bash
   aws ec2 describe-instances \
     --filters "Name=instance-state-name,Values=running,stopped" \
     --query "Reservations[].Instances[].[InstanceId,InstanceType,Tags[?Key=='Name'].Value|[0]]" \
     --output table

   aws ec2 terminate-instances --instance-ids <id1> <id2> <id3> ...
   ```

3. **Verify zero unattached EBS volumes remain:**
   ```bash
   aws ec2 describe-volumes --filters "Name=status,Values=available" --query "Volumes[].VolumeId"
   ```

4. **Verify zero Elastic IPs are allocated (idle EIPs incur hourly charges):**
   ```bash
   aws ec2 describe-addresses --query "Addresses[].AllocationId"
   ```

5. **Confirm no accidental NAT Gateways or Load Balancers exist:**
   ```bash
   aws ec2 describe-nat-gateways --filter "Name=state,Values=available" --query "NatGateways[].NatGatewayId"
   aws elbv2 describe-load-balancers --query "LoadBalancers[].LoadBalancerArn"
   ```

6. **Check AWS Billing / Cost Explorer the next day** to confirm daily spend returned to `$0.00`.
