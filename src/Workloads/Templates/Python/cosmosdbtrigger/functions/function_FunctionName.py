import logging

import azure.functions as func

# In projects without blueprint discovery, import and register bp in function_app.py.
bp = func.Blueprint()


@bp.function_name(name="function_FunctionName")
@bp.cosmos_db_trigger(
    arg_name="documents",
    connection="ConnectionValue",
    database_name="DatabaseNameValue",
    container_name="ContainerNameValue",
    lease_container_name="leases",
    create_lease_container_if_not_exists=True,
)
def main(documents: func.DocumentList) -> None:
    for document in documents:
        logging.info("Document %s changed.", document.get("id"))
