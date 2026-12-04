import logging

import azure.functions as func

# In projects without blueprint discovery, import and register bp in function_app.py.
bp = func.Blueprint()


@bp.function_name(name="function_FunctionName")
@bp.service_bus_topic_trigger(
    arg_name="message",
    topic_name="TopicNameValue",
    subscription_name="SubscriptionNameValue",
    connection="ConnectionValue",
)
def main(message: func.ServiceBusMessage) -> None:
    logging.info("Received message %s: %s", message.message_id, message.get_body().decode("utf-8"))
