import json
import zipfile
from pathlib import Path

root = Path(r"F:\Enverus")
workflow = json.loads((root / "power-automate" / "workflow.json").read_text(encoding="utf-8"))
definition = workflow["definition"]

flow_id = "c4a1e7b2-6d58-4f0a-9b33-1e8a7c2d4f60"
api_id = "a91c3e44-2b17-4d6e-8f05-6c0b9a1d3e77"
connection_id = "b72d4f18-90aa-4c33-ae61-5d8e2f7a1c04"

flow_resource = {
    "name": flow_id,
    "id": f"/providers/Microsoft.Flow/flows/{flow_id}",
    "type": "Microsoft.Flow/flows",
    "properties": {
        "apiId": "/providers/Microsoft.PowerApps/apis/shared_logicflows",
        "displayName": "Calendly webhook to Salesforce",
        "description": "Receives a validated webhook envelope from the Azure Function and creates or updates Integration Event (Integration_Event__c).",
        "definition": definition,
        "connectionReferences": {
            "shared_salesforce": {
                "connectionName": "shared_salesforce",
                "source": "Embedded",
                "id": "/providers/Microsoft.PowerApps/apis/shared_salesforce",
                "tier": "NotSpecified",
            }
        },
        "flowFailureAlertSubscribed": False,
        "isManaged": False,
    },
}

manifest = {
    "schema": "1.0",
    "details": {
        "displayName": "Calendly webhook to Salesforce",
        "description": "Import this package, choose the Salesforce connection for this environment, then paste the new HTTP trigger URL into Key Vault.",
        "createdTime": "2026-11-17T17:00:00.0000000Z",
        "packageTelemetryId": "d5e6f708-192a-4b3c-8d4e-5f60718293a4",
        "creator": "Webhook Gateway",
        "sourceEnvironment": "",
    },
    "resources": {
        flow_id: {
            "type": "Microsoft.Flow/flows",
            "suggestedCreationType": "New",
            "creationType": "New",
            "details": {"displayName": "Calendly webhook to Salesforce"},
            "configurableBy": "User",
            "hierarchy": "Root",
            "dependsOn": [api_id, connection_id],
        },
        api_id: {
            "id": "/providers/Microsoft.PowerApps/apis/shared_salesforce",
            "name": "shared_salesforce",
            "type": "Microsoft.PowerApps/apis",
            "suggestedCreationType": "Existing",
            "details": {"displayName": "Salesforce"},
            "configurableBy": "System",
            "hierarchy": "Child",
            "dependsOn": [],
        },
        connection_id: {
            "type": "Microsoft.PowerApps/apis/connections",
            "suggestedCreationType": "Existing",
            "creationType": "Existing",
            "details": {"displayName": "Salesforce"},
            "configurableBy": "User",
            "hierarchy": "Child",
            "dependsOn": [api_id],
        },
    },
}

package_dir = root / "power-automate" / "package"
flow_dir = package_dir / "Microsoft.Flow" / "flows" / flow_id
flow_dir.mkdir(parents=True, exist_ok=True)

def dump(path: Path, payload: object) -> None:
    path.write_text(json.dumps(payload, indent=2), encoding="utf-8")

dump(package_dir / "manifest.json", manifest)
dump(flow_dir / "definition.json", flow_resource)
dump(flow_dir / "apisMap.json", {"shared_salesforce": api_id})
dump(flow_dir / "connectionsMap.json", {"shared_salesforce": connection_id})

zip_path = root / "power-automate" / "CalendlyToSalesforce.zip"
if zip_path.exists():
    zip_path.unlink()

with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED) as archive:
    for file in package_dir.rglob("*"):
        if file.is_file():
            archive.write(file, file.relative_to(package_dir).as_posix())

print(zip_path)
print("entries:")
with zipfile.ZipFile(zip_path) as archive:
    for name in archive.namelist():
        print(" ", name)
