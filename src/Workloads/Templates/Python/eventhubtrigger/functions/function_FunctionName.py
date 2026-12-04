import logging

import azure.functions as func

# In projects without blueprint discovery, import and register bp in function_app.py.
bp = func.Blueprint()


@bp.function_name(name="function_FunctionName")
@bp.event_hub_message_trigger(arg_name="event", event_hub_name="EventHubNameValue", connection="ConnectionValue")
def main(event: func.EventHubEvent) -> None:
    logging.info("Received event: %s", event.get_body().decode("utf-8"))
