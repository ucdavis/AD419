#!/usr/bin/env bash
# Creates the local stand-in for the Associations app database on CAES-DONBOT:
# a database on the local SQL Server container holding the tables from
# associations-app-tables.sql. Safe to run again; existing tables are kept.
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
sqlcmd="${SQLCMD:-sqlcmd}"
server="${ASSOCIATIONS_APP_SERVER:-localhost,14333}"
user="${ASSOCIATIONS_APP_USER:-sa}"
password="${ASSOCIATIONS_APP_PASSWORD:-LocalDev123!}"
database="${ASSOCIATIONS_APP_DATABASE:-AssociationsAppDev}"

if ! command -v "$sqlcmd" >/dev/null 2>&1; then
  echo "sqlcmd was not found. Install it or set SQLCMD to its path and try again." >&2
  exit 1
fi

if [[ ! "$database" =~ ^[A-Za-z0-9_-]+$ ]]; then
  echo "ASSOCIATIONS_APP_DATABASE must contain only letters, digits, underscores and hyphens." >&2
  exit 1
fi

run() {
  "$sqlcmd" -S "$server" -U "$user" -P "$password" -C -b "$@"
}

run -d master -Q "IF DB_ID(N'$database') IS NULL CREATE DATABASE [$database];"

existing="$(run -d "$database" -h -1 -W -Q "SET NOCOUNT ON; SELECT COUNT(*) FROM sys.tables WHERE name IN ('Project', 'ProjXOrgR', 'AllAE_Expenses', 'Associations', 'OrgR_x_FinancialDepartment', 'CurrentFiscalYear');")"
existing="$(echo "$existing" | tr -d '[:space:]')"

if [[ "$existing" == "6" ]]; then
  echo "$database already has the Associations app tables."
  exit 0
fi

if [[ "$existing" != "0" ]]; then
  echo "$database has some of the Associations app tables but not all ($existing of 6). Drop the database and run this again." >&2
  exit 1
fi

run -d "$database" -i "$script_dir/associations-app-tables.sql"
echo "Created the Associations app tables in $database."
